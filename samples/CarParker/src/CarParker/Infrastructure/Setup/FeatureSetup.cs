using System.Text.Json.Serialization.Metadata;
using CarParker.Features;
using CarParker.Features.Admin;
using CarParker.Features.Alerts;
using CarParker.Features.Analytics;
using CarParker.Features.Bookings;
using CarParker.Features.Guard;
using CarParker.Features.Insurance;
using CarParker.Features.Lots;
using Microsoft.Extensions.Http.Resilience;

namespace CarParker.Infrastructure.Setup;

public static class FeatureSetup
{
    public static WebApplicationBuilder AddBlogFeatures(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        services
            .AddSignalR()
            .AddJsonProtocol(o =>
            {
                // The live-props transport (InertiaSetup) pins its source-generated context into the hub payload
                // resolver chain. Keep a reflection resolver behind it so this app's own hubs keep sending typed payloads.
                var chain = o.PayloadSerializerOptions.TypeInfoResolverChain;
                if (!chain.OfType<DefaultJsonTypeInfoResolver>().Any())
                    chain.Add(new DefaultJsonTypeInfoResolver());
            });
        services.AddSingleton<RealtimeEvents>();
        services.AddScoped<AlertsService>();
        services.AddScoped<AdminService>();
        services.AddScoped<TeamService>();
        services.AddScoped<AuthService>();
        services.AddScoped<BookingsService>();
        services.AddScoped<ReceiptsService>();
        services.AddScoped<GuardService>();
        services.AddScoped<InsuranceService>();
        services.AddScoped<LotAnalyticsService>();
        services.AddScoped<LotsService>();
        services.AddScoped<PreferencesService>();
        services.AddScoped<UploadsService>();

        services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30));
        // Background work runs on Runwick (RunwickSetup registers the jobs and handlers).
        services.AddSingleton<JobEnqueuer>();
        services.AddSingleton<PrincipalCache>();
        services.AddMemoryCache();
        services.AddSingleton<Storage>();
        // Runwick already retries; a retried POST could double-send an email.
        services
            .AddHttpClient<Mailer>()
            .AddStandardResilienceHandler(o => o.Retry.DisableFor(HttpMethod.Post));
        return builder;
    }
}
