using Inertia.Net.Pwa;
using Microsoft.Extensions.Options;
using TechLandier.Features;
using TechLandier.Infrastructure;
using TechLandier.Infrastructure.Setup;

DotNetEnv.Env.NoClobber().TraversePath().Load();
var builder = WebApplication.CreateBuilder(args);
builder.Configuration.ApplyPlainNames();
builder.AddStoreData().AddStoreAuth().AddStoreInertia().AddStoreFeatures().AddStoreRunwick();

builder.AddAppPwa();
var app = builder.Build();
if (await Cli.TryRunAsync(app, args))
    return;

// The dashboard and its management API are terminal branches: map them before UseInertia so the
// app's Inertia version check never sees their requests.
app.MapRunwickDashboard(RunwickSetup.DashboardPath);
app.MapRunwickManagement(RunwickSetup.ManagementPath);
app.MapRunwickManagementLogin();
app.UseStorePipeline();
app.MapHub<StoreHub>("/realtime", options => options.CloseOnAuthenticationExpiration = true);

// Live props: admin dashboards, customer notifications and order timelines refresh over SSE; the PostgreSQL
// backplane forwards publishes from every instance and from Runwick jobs.
app.MapInertiaLiveSse();
app.MapInertiaPwa().RequireRateLimiting("writes");

app.MapGet(
    "/error",
    () => Render("Error", new InertiaProps { ["status"] = 500 }).WithStatusCode(500)
);
app.MapHealthChecks("/health");

// The client heartbeat proves the session is alive; unnamed so the route generator skips it.
app.MapGet("/ping", () => Results.NoContent());

// One-click unsubscribe pages, and (Development only) the email template gallery.
app.MapEmailEndpoints();
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
QuestPDF.Settings.UseSystemFonts = false;
app.MapInertiaDevTools();

var features = app.MapGroup("").AddEndpointFilter<FeatureResponses>();
features.MapStore();
features.MapCheckout();
features.MapOrders();
features.MapReviews();
features.MapCredit();
features.MapCare();
features.MapSupport();
features.MapDeliveries();
features.MapAlerts();
features.MapAccount();
features.MapAdmin();
features.MapManagement();
features.MapDocuments();
features.MapAuth();
features.MapUploads();
if (RunwickSetup.DemoEnabled(app.Configuration, app.Environment))
    app.MapRunwickDemoJobs();

// Routes opt into prewarming individually; this is the only hand-off to the library's startup warmer.
if (
    app.Configuration.GetValue("Inertia:Ssr", true)
    && app.Services.GetRequiredService<SsrPrewarmRoutes>().Urls is { Count: > 0 } urls
)
{
    var paths = app
        .Services.GetRequiredService<IOptionsMonitor<InertiaOptions>>()
        .Get(Options.DefaultName)
        .Ssr.Cache.PrewarmPaths;
    foreach (var url in urls)
        paths.Add(url);
}

app.Run();

public partial class Program;
