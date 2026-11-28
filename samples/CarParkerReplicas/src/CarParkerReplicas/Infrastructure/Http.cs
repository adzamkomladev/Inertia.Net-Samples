using System.Security.Claims;
using CarParker.Features;
using CarParker.Features.Alerts;

namespace CarParker.Infrastructure;

public static class HttpExtensions
{
    public static Guid UserId(this ClaimsPrincipal user) =>
        Guid.Parse(
            user.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? throw new InvalidOperationException("Not signed in.")
        );

    public static Guid? UserIdOrNull(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public static bool IsAdmin(this ClaimsPrincipal user) =>
        string.Equals(
            user.FindFirstValue(AuthHelpers.RoleClaim),
            "admin",
            StringComparison.OrdinalIgnoreCase
        );

    public static IResult NotFoundPage() =>
        Render("Error", new InertiaProps { ["status"] = 404 }).WithStatusCode(404);

    /// 403 for "you don't own this". Not Results.Forbid(): that goes through the cookie handler's AccessDeniedPath.
    public static IResult Forbidden() => Results.StatusCode(StatusCodes.Status403Forbidden);

    public static string? AppBaseUrl(this IConfiguration config) =>
        config["App:BaseUrl"] is { } url && !string.IsNullOrWhiteSpace(url)
            ? url.Trim().TrimEnd('/')
            : null;
}

/// Orders Guids the way MongoDB orders Standard UUIDs (bytewise, which is chronological for UUIDv7), so in-memory merges agree with keyset filters.
public sealed class GuidByteOrder : IComparer<Guid>
{
    public static readonly GuidByteOrder Instance = new();

    public int Compare(Guid a, Guid b) =>
        a.ToByteArray(true).AsSpan().SequenceCompareTo(b.ToByteArray(true));
}

/// Flash payload read by the client's toaster (`page.flash.toast`).
public sealed record Toast(string Type, string Message);

/// <summary>The whole flash object, used by the generated TypeScript declarations.</summary>
public sealed record Flash(Toast? Toast);

/// <summary>The props shared on every page, used by the generated TypeScript declarations.</summary>
public sealed record SharedPageProps(
    string AppName,
    SharedAuthDto Auth,
    NotificationSummary? Notifications
);

/// <summary>What a service action wants the route handler to tell the browser. One branch applies: Errors (back + field
/// errors), Flash (back + toast), Redirect (optionally after a flash), NotFound (404 page) or Forbidden (403).</summary>
public sealed record Outcome(
    IDictionary<string, string>? Errors = null,
    Toast? Flash = null,
    string? Redirect = null,
    bool NotFound = false,
    bool Forbidden = false
)
{
    public static Outcome Fail(string field, string message) =>
        new(Errors: new Dictionary<string, string> { [field] = message });

    public static Outcome FlashBack(Toast toast) => new(Flash: toast);

    public static Outcome FlashThenRedirect(Toast toast, string url) =>
        new(Flash: toast, Redirect: url);

    public static Outcome RedirectTo(string url) => new(Redirect: url);

    public static Outcome Missing() => new(NotFound: true);

    public static Outcome Denied() => new(Forbidden: true);

    public IResult ToResult(HttpContext ctx)
    {
        if (NotFound)
            return HttpExtensions.NotFoundPage();
        if (Forbidden)
            return HttpExtensions.Forbidden();
        if (Errors is not null)
            return Back().WithErrors(Errors);
        if (Redirect is not null)
        {
            if (Flash is not null)
                ctx.Inertia().Flash("toast", Flash);
            return Results.Redirect(Redirect);
        }
        return Flash is not null ? Back().WithFlash("toast", Flash) : Back();
    }
}

public static class EnvironmentAliases
{
    /// Plain env names (DATABASE_URL, S3_*, ...) override appsettings*.json, but never a canonical `Section:Key`/`Section__Key`
    /// set by a real env var, command line or UseSetting. Call right after CreateBuilder.
    public static void ApplyPlainNames(this IConfigurationManager config)
    {
        bool Explicit(string key) =>
            ((IConfigurationRoot)config).Providers.Any(p =>
                p is not Microsoft.Extensions.Configuration.Json.JsonConfigurationProvider
                && p.TryGet(key, out var v)
                && !string.IsNullOrEmpty(v)
            );

        foreach (
            var (name, key) in new (string, string)[]
            {
                ("CRON_ENABLED", "Cron:Enabled"),
                ("CRON_ORPHAN_ASSETS", "Cron:orphan-assets"),
                ("CRON_PRUNE_UNVERIFIED", "Cron:prune-unverified"),
                ("CRON_LOTS_STAT_ROLLUP", "Cron:lots-stat-rollup"),
                ("CRON_RESERVATION_SWEEPER", "Cron:reservation-sweeper"),
                ("CRON_NO_SHOW_CHECK", "Cron:no-show-check"),
                ("CRON_OVERSTAY_CHECK", "Cron:overstay-check"),
                ("CRON_POLICY_EXPIRY", "Cron:policy-expiry"),
                ("DATABASE_URL", "ConnectionStrings:Default"),
                ("DATA_DIR", "App:DataDir"),
                ("APP_NAME", "App:Name"),
                ("APP_BASE_URL", "App:BaseUrl"),
                ("ANALYTICS_SALT", "App:AnalyticsSalt"),
                ("TRUSTED_PROXY_NETWORKS", "App:TrustedProxyNetworks"),
                ("S3_ENDPOINT", "Storage:ServiceUrl"),
                ("S3_REGION", "Storage:Region"),
                ("S3_BUCKET", "Storage:Bucket"),
                ("S3_PUBLIC_BUCKET", "Storage:PublicBucket"),
                ("S3_ACCESS_KEY", "Storage:AccessKey"),
                ("S3_SECRET_KEY", "Storage:SecretKey"),
                ("S3_PUBLIC_URL", "Storage:PublicBaseUrl"),
                ("S3_PUBLIC_ENDPOINT", "Storage:PublicServiceUrl"),
                ("STORAGE_FORCED_PATH_STYLE", "Storage:ForcePathStyle"),
                ("EMAIL_API_KEY", "Maileroo:ApiKey"),
                ("EMAIL_FROM_ADDRESS", "Maileroo:From"),
                ("EMAIL_FROM_NAME", "Maileroo:FromName"),
                ("JOBS_CONCURRENCY", "Jobs:Concurrency"),
                ("JOBS_ENABLED", "Jobs:Enabled"),
                ("SSR_ENABLED", "Inertia:Ssr"),
                ("SSR_EXECUTABLE", "Inertia:SsrExecutable"),
                ("SSR_TIMEOUT_SECONDS", "Inertia:SsrTimeoutSeconds"),
                ("SSR_CACHE_SECONDS", "Inertia:SsrCacheSeconds"),
                ("SSR_STALE_SECONDS", "Inertia:SsrStaleSeconds"),
                ("REDIS_URL", "Redis:Url"),
                ("REPLICAS_ENABLED", "Replicas:Enabled"),
                ("REPLICA_NAMESPACE", "Replicas:Namespace"),
                ("CACHE_VERSION", "Cache:Version"),
                ("CACHE_MAX_ENTRY_BYTES", "Cache:MaxEntryBytes"),
                ("AUTH_SECURE_COOKIES", "Auth:SecureCookies"),
                ("DATABASE_INITIALIZE_ON_STARTUP", "Database:InitializeOnStartup"),
                ("RUNWICK_DATABASE_URL", "Runwick:DatabaseUrl"),
                ("RUNWICK_ENABLED", "Runwick:Enabled"),
                ("RUNWICK_ADMIN_USERNAME", "Runwick:Management:Username"),
                ("RUNWICK_ADMIN_PASSWORD", "Runwick:Management:Password"),
                ("RUNWICK_DEMO_ENABLED", "Runwick:Demo:Enabled"),
            }
        )
            if (config[name] is { } value && !Explicit(key))
                config[key] = value;
    }
}
