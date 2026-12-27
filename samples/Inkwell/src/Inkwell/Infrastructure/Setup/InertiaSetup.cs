using Inkwell.Data;
using Inkwell.Features.Auth;
using Inkwell.Features.Notifications;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Inkwell.Infrastructure.Setup;

public static class InertiaSetup
{
    public static WebApplicationBuilder AddBlogInertia(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        var services = builder.Services;

        services.AddValidation();
        services.AddProblemDetails();
        // Traffic arrives through a TLS-terminating proxy, so compression has to be enabled for HTTPS.
        services.AddResponseCompression(o => o.EnableForHttps = true);
        services.AddInertiaDevTools(o =>
        {
            o.FullPageBudgetBytes = 64 * 1024;
            o.PartialPageBudgetBytes = 32 * 1024;
            // Operational endpoints are noisy and never need a recorded page entry.
            o.ExcludePaths.Add("/health");
            o.ExcludePaths.Add("/ping");
            o.ExcludePaths.Add("/inertia-live");
            o.ExcludePaths.Add("/build/*");
        });
        services.AddInertia(o =>
        {
            // A POST that renders the next page inline (login, publish, update) writes the GET address the browser
            // should show into the page object, so one request carries the write and the next page instead of a
            // redirect plus a second full visit (the playbook's "return the next page from the POST").
            o.UrlResolver = PageUrl.Resolve;
            // Back() can fall back to the remembered URL when the Referer is missing (privacy browsers, some proxies);
            // partial reloads are remembered too, so a refresh keeps the filtered view.
            o.State.RememberPreviousUrl = true;
            o.State.RememberPartialReloads = true;
            o.Share("appName", Once(() => config["App:Name"] ?? "Inkwell"));
            o.Share(
                "auth",
                ctx =>
                {
                    if (ctx.User.UserId() is not { } id)
                        return Prop(() => new SharedAuthDto(null));
                    // Inertia.Net 1.9 supplies the DbContext from the request, or from a dedicated scope for a
                    // stale-while-revalidate refresh that outlives the response.
                    async Task<SharedAuthDto> LoadAuth(AppDb db, CancellationToken token) =>
                        await SharedAuth.LoadAsync(db, id, token);
                    return Prop<AppDb, SharedAuthDto>(LoadAuth)
                        .Cache(
                            AuthCache.Key(id),
                            AuthCache.FreshFor,
                            AuthCache.StaleFor,
                            [AuthCache.Tag(id)]
                        );
                }
            );
            o.Share(
                "notifications",
                ctx =>
                {
                    if (ctx.User.UserId() is not { } id)
                        return Prop(() => (NotificationSummary?)null);
                    async Task<NotificationSummary> Load(
                        NotificationsService service,
                        CancellationToken token
                    ) => await service.SummaryAsync(id, token);
                    return Prop<NotificationsService, NotificationSummary>(Load)
                        .Cache(
                            NotificationsCache.Key(id),
                            NotificationsCache.FreshFor,
                            NotificationsCache.StaleFor,
                            [NotificationsCache.Tag(id)]
                        )
                        // The badge and the open inbox refresh themselves when a notification is created or read elsewhere;
                        // publish points invalidate the cache first, so every reload reads fresh rows.
                        .Live(NotificationEvents.Created(id))
                        .Throttle(TimeSpan.FromMilliseconds(200));
                }
            );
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
            o.Vite.PageModule = component => $"ClientApp/pages/{component}.tsx";
            o.Vite.PreloadPageImports = true;
            // dotnet watch alone starts the Vite dev server in Development; tests opt out.
            o.Vite.StartDevServer =
                builder.Environment.IsDevelopment()
                && config.GetValue("Inertia:StartDevServer", true);
            // Cached props live in a bounded private cache instead of the unbounded shared IMemoryCache.
            o.Props.CacheMaxBytes = 64 * 1024 * 1024;
            // Skipped while the Vite dev server runs (it does SSR itself) or the bundle is missing.
            o.Ssr.BundlePath = "ssr/ssr.js";
            o.Ssr.Cache.RenderRevision = config["Inertia:SsrRenderRevision"];
            o.Ssr.Mode = SsrMode.Preferred;
            // Anonymous visitors share one server-rendered entry per URL; the performance test zeroes this.
            var ssrCacheSeconds = config.GetValue("Inertia:SsrCacheSeconds", 300);
            if (ssrCacheSeconds < 0)
                throw new InvalidOperationException(
                    "Inertia:SsrCacheSeconds must be zero or a positive number of seconds."
                );
            o.Ssr.Cache.Duration = TimeSpan.FromSeconds(ssrCacheSeconds);
            // Past the fresh window the last render is still served while one request re-renders (1.5). A visitor never
            // waits for a render that a burst of identical page loads would otherwise queue behind.
            var ssrStaleSeconds = config.GetValue("Inertia:SsrStaleSeconds", 60);
            if (ssrStaleSeconds < 0)
                throw new InvalidOperationException(
                    "Inertia:SsrStaleSeconds must be zero or a positive number of seconds."
                );
            o.Ssr.Cache.StaleFor =
                ssrCacheSeconds > 0 ? TimeSpan.FromSeconds(ssrStaleSeconds) : TimeSpan.Zero;
            // Inertia.Net 1.12 prewarms the anonymous public feed through the app's own pipeline once the managed
            // Node sidecar is ready, so the first visitor after a deploy gets cached server-rendered HTML instead
            // of a cold render. Override with Inertia__SsrPrewarmPaths__0=... when the public entry changes.
            if (config.GetValue("Inertia:SsrPrewarm", true))
            {
                var prewarmPaths =
                    config.GetSection("Inertia:SsrPrewarmPaths").Get<string[]>() ?? ["/posts"];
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
            // Vite may compile a page on its first request, so development allows longer.
            var timeoutSeconds = config.GetValue<double>(
                "SSR_TIMEOUT_SECONDS",
                builder.Environment.IsDevelopment() ? 30 : 5
            );
            if (!double.IsFinite(timeoutSeconds) || timeoutSeconds <= 0)
                throw new InvalidOperationException(
                    "SSR_TIMEOUT_SECONDS must be a positive finite number."
                );
            o.Ssr.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
            o.Ssr.UseNodeProcess(n =>
            {
                n.BundlePath = "ssr/ssr.js";
                n.InheritEnvironment = false;
                n.Executable = config["Inertia:SsrExecutable"] ?? "bun"; // the bundle is plain JS; Bun runs it like Node
                // Overridable so the sample can run beside another app that already owns the default port.
                n.BasePort = config.GetValue("Inertia:SsrBasePort", 13714);
            });
        });

        // Live props use Server-Sent Events: one EventSource stream via @inertia-dotnet/client/sse, no sticky sessions.
        // A user may subscribe to their own channel and nothing else.
        services
            .AddInertiaLive()
            .AddSse(o =>
                o.Authorize(
                    async (context, channel, _) =>
                        await ValueTask.FromResult(
                            channel.Name == $"users.{context.UserIdentifier}"
                        )
                )
            );

        // Only the public feed and post pages go through SSR; private pages use the plain root view.
        var rootViewType = services
            .Single(d => d.ServiceType == typeof(IInertiaRootView))
            .ImplementationType!;
        services.AddSingleton<IInertiaRootView>(provider => new PublicPostRootView(
            (IInertiaRootView)ActivatorUtilities.CreateInstance(provider, rootViewType),
            provider.GetRequiredService<ViteAssets>(),
            provider.GetRequiredService<IHostEnvironment>()
        ));

        services
            .AddHealthChecks()
            .AddDbContextCheck<AppDb>("db")
            .AddInertiaSsr(failureStatus: HealthStatus.Degraded);
        return builder;
    }
}
