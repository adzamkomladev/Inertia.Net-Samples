using Inertia.Net;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TechLandier.Caching;
using TechLandier.Data;
using TechLandier.Features;
using TechLandier.Infrastructure;
using TechLandierDistributed.MainApp;

namespace TechLandier.Infrastructure.Setup;

public static class InertiaSetup
{
    public static WebApplicationBuilder AddStoreInertia(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        var secureCookies = config.GetValue(
            "Auth:SecureCookies",
            !builder.Environment.IsDevelopment()
        );
        // The shared prop/SSR store must be registered before Inertia so its TryAdd default cannot win.
        builder.Services.AddStoreCache(config, builder.Environment).AddInertiaPropInvalidator();

        builder.Services.AddValidation();
        builder.Services.AddProblemDetails();
        // The app sits behind a TLS-terminating proxy, so compression has to work over HTTPS too.
        builder.Services.AddResponseCompression(o => o.EnableForHttps = true);
        builder.Services.AddInertiaDevTools(o =>
        {
            o.FullPageBudgetBytes = 64 * 1024;
            o.PartialPageBudgetBytes = 32 * 1024;
            // Operational endpoints are noisy and never need a recorded page entry.
            o.ExcludePaths.Add("/health");
            o.ExcludePaths.Add("/alive");
            o.ExcludePaths.Add("/ping");
            o.ExcludePaths.Add("/realtime");
            o.ExcludePaths.Add("/inertia-live");
            o.ExcludePaths.Add("/build/*");
        });
        builder.Services.AddInertia(o =>
        {
            // A POST that renders the next page inline (login, checkout) writes the GET address the browser should show
            // into the page object, so one request carries the write and the next page instead of a redirect plus a
            // second full visit (the playbook's "return the next page from the POST").
            o.UrlResolver = PageUrl.Resolve;
            o.Share("appName", Once(() => config["App:Name"] ?? "TechLandier"));
            o.Share<SharedAuthDto>("auth", AuthHttp.SharedAuth);
            // Category tiles for the storefront menu and footer: resolved once, kept by the client, and served from the
            // catalog cache. Home and the products index send their own copy of the same prop.
            // No expiry on purpose: a TTL puts a moving expiresAt timestamp in every page object, which makes each
            // response unique and defeats the SSR render cache (measured: product page p50 16ms -> 51ms).
            o.Share(
                "categories",
                _ =>
                {
                    static async Task<List<CategoryTile>> Load(
                        StoreService service,
                        CancellationToken token
                    ) => await service.CategoryTilesAsync(token);
                    return Prop<StoreService, List<CategoryTile>>(Load)
                        .Cache(
                            "catalog:categories",
                            StoreCache.CatalogFreshFor,
                            StoreCache.CatalogStaleFor,
                            [StoreCache.Catalog]
                        )
                        .Once("categories");
                }
            );
            o.Share(
                "notifications",
                ctx =>
                {
                    if (ctx.User.UserIdOrNull() is not { } id)
                        return Prop(() => (NotificationSummary?)null);
                    // Inertia.Net 1.9 supplies the service from the request, or from a dedicated scope for a parallel
                    // loader or a stale-while-revalidate refresh that outlives the response.
                    async Task<NotificationSummary> Load(
                        AlertsService service,
                        CancellationToken token
                    ) => await service.SummaryAsync(id, token);
                    return Prop<AlertsService, NotificationSummary>(Load)
                        .Cache(
                            NotificationsCache.Key(id),
                            NotificationsCache.FreshFor,
                            NotificationsCache.StaleFor,
                            [NotificationsCache.Tag(id)]
                        )
                        // The bell follows notification events on the owner's private channel. The publishes are
                        // made by the worker (through the shared backplane) and every publish point removes the
                        // NotificationsCache entry first, so each reload of this prop reads fresh rows.
                        .Live(LiveEvents.Notification(id))
                        .Throttle(TimeSpan.FromMilliseconds(200));
                }
            );
            // The page-data script and Vite tags carry the nonce SecurityHeadersMiddleware put in the policy.
            o.CspNonce = SecurityHeadersMiddleware.Nonce;
            // Keep live and deferred reloads working across deploys. Full visits still refresh assets.
            o.AnswerReloadsFromOldVersions = true;
            o.Pages.Directory = "ClientApp/pages";
            // Generate typed page props, shared props and flash data from the C# contracts. routes.ts is built from
            // the named endpoints in Features/*; both files are rewritten only when their content changes.
            o.TypeScript.ReloadPaths = true;
            o.TypeScript.OutputPath = "ClientApp/types/inertia.d.ts";
            o.TypeScript.RoutesOutputPath = "ClientApp/types/routes.ts";
            o.TypeScript.AddGeneratedPages().SharedProps<SharedPageProps>().FlashData<Flash>();
            // The client warms a page's data and chunk on hover, touch or focus (and the nav after idle) instead of
            // prefetching every page chunk here: on a slow connection that background load delayed the visit the
            // visitor actually made. The current page's own chunk is preloaded by PageModule below.
            o.Vite.Prefetch = VitePrefetch.None;
            // Preload the current page's lazy chunk and its static JS imports on first visit.
            o.Vite.PageModule = component => $"ClientApp/pages/{component}.vue";
            o.Vite.PreloadPageImports = true;
            // dotnet watch alone starts the Vite dev server in Development; tests and containers opt out.
            o.Vite.StartDevServer =
                builder.Environment.IsDevelopment()
                && config.GetValue("Inertia:StartDevServer", true);
            o.State.CookieName = ".tld.state";
            o.State.CookieSecurePolicy = secureCookies
                ? CookieSecurePolicy.Always
                : CookieSecurePolicy.SameAsRequest;
            o.State.RememberPreviousUrl = true;
            o.State.RememberPartialReloads = true;

            var ssrEnabled = config.GetValue("Inertia:Ssr", true);
            o.Ssr.Cache.RenderRevision = config["Inertia:SsrRenderRevision"];
            o.Ssr.Mode = ssrEnabled ? SsrMode.Preferred : SsrMode.Disabled;
            if (ssrEnabled)
            {
                // A standalone SSR pool. There is deliberately no UseNodeProcess: MainApp never ships Bun.
                var urls = config.GetSection("Inertia:SsrUrls").Get<string[]>() ?? [];
                if (urls.Length == 0)
                    urls = ["http://127.0.0.1:13714"];
                foreach (var value in urls)
                {
                    if (
                        !Uri.TryCreate(value, UriKind.Absolute, out var url)
                        || url.Scheme is not ("http" or "https")
                        || url.UserInfo.Length > 0
                    )
                        throw new InvalidOperationException(
                            $"Inertia:SsrUrls contains an invalid SSR URL: {value}"
                        );
                    o.Ssr.Urls.Add(value.TrimEnd('/'));
                }
            }

            // Identical page JSON reuses the server-rendered HTML; the cache lives in the shared cache Redis.
            var ssrCacheSeconds = config.GetValue("Inertia:SsrCacheSeconds", 300);
            if (ssrCacheSeconds < 0)
                throw new InvalidOperationException(
                    "Inertia:SsrCacheSeconds must be zero or a positive number of seconds."
                );
            o.Ssr.Cache.Duration = TimeSpan.FromSeconds(ssrCacheSeconds);
            var ssrStaleSeconds = config.GetValue("Inertia:SsrStaleSeconds", 60);
            if (ssrStaleSeconds < 0)
                throw new InvalidOperationException(
                    "Inertia:SsrStaleSeconds must be zero or a positive number of seconds."
                );
            o.Ssr.Cache.StaleFor =
                ssrCacheSeconds > 0 ? TimeSpan.FromSeconds(ssrStaleSeconds) : TimeSpan.Zero;

            // Inertia.Net 1.12 prewarms the public entry pages through MainApp's own pipeline once the app starts.
            // The remote SSR pool must already be healthy; failed warm requests are logged and the next visitor
            // simply gets a cold render. Disable with Inertia__SsrPrewarm=false when another layer warms the cache.
            if (ssrEnabled && config.GetValue("Inertia:SsrPrewarm", true))
            {
                var prewarmPaths =
                    config.GetSection("Inertia:SsrPrewarmPaths").Get<string[]>()
                    ?? ["/", "/products", "/deals"];
                foreach (var path in prewarmPaths)
                {
                    if (!path.StartsWith('/'))
                        throw new InvalidOperationException(
                            "Inertia:SsrPrewarmPaths entries must start with '/'."
                        );
                    o.Ssr.Cache.PrewarmPaths.Add(path);
                }
            }

            // A remote render is trusted input; keep the deadline short and trip the circuit quickly.
            var timeout = config.GetValue<double>("Inertia:SsrTimeoutSeconds", 2);
            if (!double.IsFinite(timeout) || timeout <= 0)
                throw new InvalidOperationException(
                    "SSR_TIMEOUT_SECONDS must be a positive, finite number."
                );
            o.Ssr.Timeout = TimeSpan.FromSeconds(timeout);
            o.Ssr.Concurrency.MaxActive = config.GetValue("Inertia:SsrMaxActive", 2);
            o.Ssr.Concurrency.MaxQueued = config.GetValue("Inertia:SsrMaxQueued", 8);
            o.Ssr.CircuitBreaker.FailureThreshold = config.GetValue(
                "Inertia:SsrFailureThreshold",
                2
            );
        });

        // Only the public storefront pages are server-rendered.
        var rootView = builder
            .Services.Single(d => d.ServiceType == typeof(IInertiaRootView))
            .ImplementationType!;
        builder.Services.AddSingleton<IInertiaRootView>(sp => new StoreRootView(
            (IInertiaRootView)ActivatorUtilities.CreateInstance(sp, rootView),
            sp.GetRequiredService<ViteAssets>(),
            sp.GetRequiredService<IHostEnvironment>()
        ));

        var health = builder.Services.AddHealthChecks().AddDbContextCheck<AppDb>();
        if (config.GetValue("Inertia:Ssr", true))
            health.AddInertiaSsr(failureStatus: HealthStatus.Degraded);
        return builder;
    }
}
