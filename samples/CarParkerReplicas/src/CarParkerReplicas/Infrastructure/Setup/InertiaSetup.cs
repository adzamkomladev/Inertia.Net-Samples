using System.Security.Claims;
using CarParker.Data;
using CarParker.Features;
using CarParker.Features.Alerts;
using CarParker.Infrastructure.Caching;
using Inertia.Net;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace CarParker.Infrastructure.Setup;

public static class InertiaSetup
{
    public static WebApplicationBuilder AddBlogInertia(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        var secureCookies = config.GetValue(
            "Auth:SecureCookies",
            !builder.Environment.IsDevelopment()
        );
        builder.Services.AddValidation();
        builder.Services.AddProblemDetails();
        // Page JSON and HTML compress five to ten times (see the Inertia.Net README). The app sits behind a
        // TLS-terminating proxy, so compression must be enabled for HTTPS.
        builder.Services.AddResponseCompression(o => o.EnableForHttps = true);
        // The Inertia DevTools extension protocol; records in Development only by default.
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
            // A POST that renders the next page inline (login, booking create) writes the GET address the browser
            // should show into the page object, so one request carries the write and the next page instead of a
            // redirect plus a second full visit (the playbook's "return the next page from the POST").
            o.UrlResolver = PageUrl.Resolve;
            o.Share("appName", Once(() => config["App:Name"] ?? "CarParker"));
            o.Share<SharedAuthDto>("auth", AuthHttp.SharedAuth);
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
                            AlertsCache.Key(id),
                            AlertsCache.FreshFor,
                            AlertsCache.StaleFor,
                            [AlertsCache.Tag(id)]
                        )
                        // The badge and the alerts page follow creation/read events on the owner's own channel; publish
                        // points remove the AlertsCache entry first, so each reload reads fresh rows. The SignalR live
                        // transport below shares the Redis backplane the raw hub uses, so every replica forwards events.
                        .Live(AlertEvents.Created(id))
                        .Throttle(TimeSpan.FromMilliseconds(200));
                }
            );
            // Cross-sample cookie isolation on localhost: other samples use their own prefixes.
            o.State.CookieName = ".cpr.state";
            o.State.CookieSecurePolicy = secureCookies
                ? CookieSecurePolicy.Always
                : CookieSecurePolicy.SameAsRequest;
            // Development check: rendering a component without a matching page file throws and names the closest match.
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
            o.Vite.PageModule = component => $"ClientApp/pages/{component}.svelte";
            o.Vite.PreloadPageImports = true;
            // dotnet watch alone starts the Vite dev server in Development; tests opt out.
            o.Vite.StartDevServer =
                builder.Environment.IsDevelopment()
                && config.GetValue("Inertia:StartDevServer", true);
            // Cached props live in a bounded private cache instead of the unbounded shared IMemoryCache.
            o.Props.CacheMaxBytes = 64 * 1024 * 1024;
            // A numbered page beyond this is empty and runs no query or count.
            o.Pagination.MaxPage = config.GetValue("Inertia:MaxPage", 1000);
            o.Ssr.Cache.RenderRevision = config["Inertia:SsrRenderRevision"];
            o.Ssr.Mode = config.GetValue("Inertia:Ssr", true)
                ? SsrMode.Preferred
                : SsrMode.Disabled;
            // Reuse a server-rendered page for a few minutes when the page JSON is identical (Inertia.Net 1.4). Anonymous
            // visitors share one entry per URL; later Inertia visits still fetch fresh JSON. The opt-in performance test
            // zeroes this so the benchmark keeps measuring the SSR parser, see InertiaPerformanceTests.
            var ssrCacheSeconds = config.GetValue("Inertia:SsrCacheSeconds", 300);
            if (ssrCacheSeconds < 0)
                throw new InvalidOperationException(
                    "Inertia:SsrCacheSeconds must be zero or a positive number of seconds."
                );
            o.Ssr.Cache.Duration = TimeSpan.FromSeconds(ssrCacheSeconds);
            // Past the fresh window the last render is still served while one request re-renders (1.5), so a busy
            // storefront never makes a visitor wait behind a burst of identical page loads.
            var ssrStaleSeconds = config.GetValue("Inertia:SsrStaleSeconds", 60);
            if (ssrStaleSeconds < 0)
                throw new InvalidOperationException(
                    "Inertia:SsrStaleSeconds must be zero or a positive number of seconds."
                );
            o.Ssr.Cache.StaleFor =
                ssrCacheSeconds > 0 ? TimeSpan.FromSeconds(ssrStaleSeconds) : TimeSpan.Zero;
            // Inertia.Net 1.12 prewarms the anonymous entry pages through each replica's own pipeline once its
            // managed Node sidecar is ready; the shared Redis cache then serves the warmed renders to every
            // replica. Disable with Inertia__SsrPrewarm=false when a deployment prewarms another way.
            if (config.GetValue("Inertia:Ssr", true) && config.GetValue("Inertia:SsrPrewarm", true))
            {
                var prewarmPaths =
                    config.GetSection("Inertia:SsrPrewarmPaths").Get<string[]>() ?? ["/", "/lots"];
                foreach (var path in prewarmPaths)
                {
                    if (!path.StartsWith('/'))
                        throw new InvalidOperationException(
                            "Inertia:SsrPrewarmPaths entries must start with '/'."
                        );
                    o.Ssr.WorkerWarmupPath ??= path;
                    o.Ssr.Cache.PrewarmPaths.Add(path);
                }
            }
            // Vite may compile a page on its first dev request, so Development gets a longer timeout.
            var timeout = config.GetValue<double>(
                "Inertia:SsrTimeoutSeconds",
                builder.Environment.IsDevelopment() ? 30 : 5
            );
            if (!double.IsFinite(timeout) || timeout <= 0)
                throw new InvalidOperationException(
                    "SSR_TIMEOUT_SECONDS must be a positive, finite number."
                );
            o.Ssr.Timeout = TimeSpan.FromSeconds(timeout);
            // The SSR bundle is plain JS; bun runs it like node (bundle path stays ssr/ssr.js). Each replica
            // supervises its own loopback Bun process; the shared cache is what all replicas reuse.
            if (config.GetValue("Inertia:Ssr", true))
                o.Ssr.UseNodeProcess(n =>
                {
                    n.InheritEnvironment = false;
                    n.Executable = config["Inertia:SsrExecutable"] ?? "bun";
                    n.BasePort = config.GetValue("Inertia:SsrBasePort", 13714);
                });
        });

        // Live props (Inertia.Net 1.6): the guard/admin consoles listen on a private staff channel authorized by
        // the role claim (the same custom claim the "admin"/"guard" policies require), and every user may join
        // only their own notification channel.
        builder
            .Services.AddInertiaLive()
            .AddSignalR(o =>
            {
                // The raw /realtime hub and the live-props hub share SignalR's Redis backplane. Inertia.Net 1.10 refuses
                // to start when another hub lifetime manager is registered unless this is explicit.
                o.AllowExternalHubLifetimeManager = true;
                o.Authorize(
                    async (context, channel, _) =>
                    {
                        var user = context.User;
                        if (channel.Name == "staff")
                            return await ValueTask.FromResult(
                                user?.FindFirstValue(AuthHelpers.RoleClaim) is "admin" or "guard"
                            );
                        return await ValueTask.FromResult(
                            context.UserIdentifier is { } id && channel.Name == $"users.{id}"
                        );
                    }
                );
            });

        // A shared Redis cache makes prop invalidation and SSR renders visible to every replica. Without
        // Redis (single app, tests) Inertia.Net's per-process memory store remains in place.
        if (ReplicaSetup.HasRedis(config))
        {
            var cacheOptions = RedisInertiaCacheOptions.FromConfiguration(
                config,
                ReplicaSetup.Namespace(builder)
            );
            builder.Services.Replace(
                ServiceDescriptor.Singleton<IInertiaCacheStore>(sp => new RedisInertiaCacheStore(
                    sp.GetRequiredService<IConnectionMultiplexer>(),
                    cacheOptions,
                    sp.GetRequiredService<ILogger<RedisInertiaCacheStore>>()
                ))
            );
            builder
                .Services.AddHealthChecks()
                .AddCheck<RedisInertiaCacheHealthCheck>(
                    "inertia-cache",
                    failureStatus: HealthStatus.Degraded,
                    tags: ["ready"]
                );
        }

        // SSR only the public pages; everything else renders client-side from app.html and never contacts the SSR process.
        var rootView = builder
            .Services.Single(d => d.ServiceType == typeof(IInertiaRootView))
            .ImplementationType!;
        builder.Services.AddSingleton<IInertiaRootView>(sp => new PublicPostRootView(
            (IInertiaRootView)ActivatorUtilities.CreateInstance(sp, rootView),
            sp.GetRequiredService<ViteAssets>(),
            sp.GetRequiredService<IHostEnvironment>()
        ));

        var health = builder.Services.AddHealthChecks().AddCheck<MongoHealthCheck>("mongodb");
        // SSR and cache outages are Degraded: Inertia falls back to client rendering and the database.
        if (config.GetValue("Inertia:Ssr", true))
            health.AddInertiaSsr("inertia-ssr", HealthStatus.Degraded);
        return builder;
    }
}
