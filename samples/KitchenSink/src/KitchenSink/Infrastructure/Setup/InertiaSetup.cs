using KitchenSink.Data;
using KitchenSink.Features;
using KitchenSink.Features.Crm;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;

namespace KitchenSink.Infrastructure.Setup;

public static class InertiaSetup
{
    public static WebApplicationBuilder AddKitchenSinkInertia(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration;

        // Simulated latency is real in the UI and near-zero in tests (Demo:DelayScale).
        builder.Services.AddSingleton(
            new Infrastructure.DemoTiming(config.GetValue("Demo:DelayScale", 1.0))
        );
        builder.Services.AddProblemDetails();
        builder.Services.AddResponseCompression(o => o.EnableForHttps = true);
        builder.Services.AddInertiaDevTools(o =>
        {
            o.FullPageBudgetBytes = 64 * 1024;
            o.PartialPageBudgetBytes = 32 * 1024;
            // Operational and transport endpoints are noisy and never need a recorded page entry.
            o.ExcludePaths.Add("/health");
            o.ExcludePaths.Add("/error");
            o.ExcludePaths.Add("/inertia-live");
            o.ExcludePaths.Add("/inertia-live/signalr");
            o.ExcludePaths.Add("/build/*");
        });
        builder.Services.AddInertia(o =>
        {
            o.Share("name", config["App:Name"] ?? "Inertia Kitchen Sink");

            o.Share(
                "auth",
                context =>
                {
                    if (
                        context.User.Identity?.IsAuthenticated != true
                        || context.User.UserId() is not { } id
                    )
                    {
                        return Prop(() => new AuthDto());
                    }

                    static async Task<AuthDto> Load(
                        AppDb db,
                        int userId,
                        CancellationToken cancellationToken
                    )
                    {
                        var user = await db
                            .Users.AsNoTracking()
                            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
                        return new AuthDto { User = user?.ToSharedDto() };
                    }

                    return Prop<AppDb, AuthDto>(
                        (db, cancellationToken) => Load(db, id, cancellationToken)
                    );
                }
            );

            o.Share(
                "sidebarOpen",
                context =>
                    !context.Request.Cookies.TryGetValue("sidebar_state", out var cookie)
                    || cookie == "true"
            );
            o.Share("queryMethod", config.GetValue("Demo:QueryMethod", true));

            o.Share(
                "demoResetAt",
                context =>
                {
                    if (context.User.Identity?.IsAuthenticated != true)
                    {
                        return Prop(() => (DateTime?)null);
                    }

                    static async Task<DateTime?> Load(
                        AppDb db,
                        CancellationToken cancellationToken
                    ) => await DemoSeeder.ResetAtAsync(db, cancellationToken);

                    return Prop<AppDb, DateTime?>(Load).Live(DemoEvents.Reset);
                }
            );

            // Keep live and deferred reloads working across deploys. Full visits still refresh assets.
            o.AnswerReloadsFromOldVersions = true;
            // Only the dashboard counts are safe to start before Vue boots.
            o.FetchDeferredPropsEarly = true;
            o.AllowEarlyFetch = (http, group) =>
                http.Request.Path == "/dashboard"
                && group == "totalContacts,totalOrganizations,recentNotesCount";
            o.Pages.Directory = "ClientApp/pages";
            // Preload the current page's lazy chunk and its static JS imports on first visit.
            o.Vite.PageModule = component => $"ClientApp/pages/{component}.vue";
            o.Vite.PreloadPageImports = true;
            // dotnet watch alone starts the Vite dev server in Development; tests opt out.
            o.Vite.StartDevServer =
                builder.Environment.IsDevelopment()
                && config.GetValue("Inertia:StartDevServer", true);
            // Cached props live in a bounded private cache instead of the unbounded shared IMemoryCache.
            o.Props.CacheMaxBytes = 64 * 1024 * 1024;
            // The default version is the Vite manifest hash. The Location Event demo simulates a deployment for
            // one request; the protocol middleware then answers a current client with a 409 naming the new version.
            o.VersionResolver = context =>
                context.Request.Path.StartsWithSegments("/features/events/location-event/deploy")
                    ? "new-asset-version-hash"
                    : null;
            o.Pagination.MaxPage = 1000;
            o.State.UseSession();
            o.State.RememberPreviousUrl = true;
            o.State.RememberPartialReloads = true;
            o.Ssr.Mode = SsrMode.Disabled;
        });

        // Both live transports are available in the same app. The client picks one at build time with
        // VITE_LIVE_TRANSPORT=sse (default) or signalr; the endpoints stay separate so either can be exercised.
        builder.Services.AddInertiaLive().AddSse().AddSignalR();

        return builder;
    }
}
