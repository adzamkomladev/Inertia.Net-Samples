using Inertia.Net;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using TechLandier.Data;
using TechLandier.Features;

namespace TechLandier.Infrastructure.Setup;

public static class InertiaSetup
{
    public static WebApplicationBuilder AddStoreInertia(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        builder.Services.AddValidation();
        builder.Services.AddProblemDetails();
        // Route registrations add only the URLs that opted into prewarming; InertiaSetup never guesses them.
        builder.Services.AddSingleton<SsrPrewarmRoutes>();
        // The app sits behind a TLS-terminating proxy, so compression has to work over HTTPS too.
        builder.Services.AddResponseCompression(o => o.EnableForHttps = true);
        builder.Services.AddInertiaDevTools(o =>
        {
            o.FullPageBudgetBytes = 64 * 1024;
            o.PartialPageBudgetBytes = 32 * 1024;
            // Operational endpoints are noisy and never need a recorded page entry.
            o.ExcludePaths.Add("/health");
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
                        // The bell and the alerts page follow creation/read events on the owner's own channel; publish
                        // points remove the NotificationsCache entry first, so each reload reads fresh rows.
                        .Live(UserEvents.Notification(id))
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
            // dotnet watch alone starts the Vite dev server in Development; tests opt out.
            o.Vite.StartDevServer =
                builder.Environment.IsDevelopment()
                && config.GetValue("Inertia:StartDevServer", true);
            // Cached props live in a bounded private cache instead of the unbounded shared IMemoryCache.
            o.Props.CacheMaxBytes = 64 * 1024 * 1024;
            o.Ssr.Cache.RenderRevision = config["Inertia:SsrRenderRevision"];
            o.Ssr.Mode = config.GetValue("Inertia:Ssr", true)
                ? SsrMode.Preferred
                : SsrMode.Disabled;
            // Vite compiles a page on its first dev request, so Development gets a longer timeout.
            var timeout = config.GetValue<double>(
                "Inertia:SsrTimeoutSeconds",
                builder.Environment.IsDevelopment() ? 30 : 5
            );
            if (!double.IsFinite(timeout) || timeout <= 0)
                throw new InvalidOperationException(
                    "SSR_TIMEOUT_SECONDS must be a positive, finite number of seconds."
                );
            o.Ssr.Timeout = TimeSpan.FromSeconds(timeout);
            // Pages opt into the render cache and startup prewarm on their own route; a page without
            // WithSsrCache is rendered on every first visit and is never warmed.
            // V8 has native assets for Linux x64 only, and Vite renders during Development while it runs.
            // Start V8 when Vite is not the dev server; an unsupported host falls back to client rendering.
            var viteDevServer =
                builder.Environment.IsDevelopment()
                && config.GetValue("Inertia:StartDevServer", true);
            if (
                config.GetValue("Inertia:Ssr", true)
                && !viteDevServer
                && OperatingSystem.IsLinux()
                && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture
                    == System.Runtime.InteropServices.Architecture.X64
            )
            {
                if (config.GetValue("Inertia:SsrPrewarm", true))
                    o.Ssr.WorkerWarmupPath = "/";
                o.Ssr.UseV8(v8 =>
                {
                    v8.BundlePath = "ssr/embedded.js";
                    v8.Workers = 1;
                    v8.HeapLimitBytes = 128L * 1024 * 1024;
                    v8.StartupTimeout = TimeSpan.FromSeconds(10);
                });
            }
        });

        // Live props over Server-Sent Events, with PostgreSQL LISTEN/NOTIFY as the backplane: an event published by
        // a request or a Runwick job reaches every instance, including this one, without sticky sessions.
        var live = builder
            .Services.AddInertiaLive()
            .AddSse(o =>
                o.Authorize(
                    async (context, channel, _) =>
                    {
                        if (channel.Name == "admins")
                            return await ValueTask.FromResult(
                                context.User?.IsInRole("admin") == true
                            );
                        return await ValueTask.FromResult(
                            context.UserIdentifier is { } id && channel.Name == $"users.{id}"
                        );
                    }
                )
            );
        var databaseUrl =
            config["DATABASE_URL"]
            ?? config.GetConnectionString("Default")
            ?? throw new InvalidOperationException("DATABASE_URL is required.");
        live.AddPostgresBackplane(o =>
        {
            o.ConnectionString = DatabaseConnection.Parse(databaseUrl);
            // A channel per app keeps another deployment on the same database from receiving these events.
            o.Channel = config["Inertia:Live:PostgresChannel"] ?? "techlandier_live";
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
            health.AddInertiaSsr();
        return builder;
    }
}
