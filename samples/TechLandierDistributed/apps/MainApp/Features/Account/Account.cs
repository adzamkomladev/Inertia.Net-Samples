using System.Security.Claims;
using TechLandier.Infrastructure;

namespace TechLandier.Features;

public static class Account
{
    public static void MapAccount(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/account")
            .RequireAuthorization("verified")
            .RequireRateLimiting("writes");
        group.MapGet("/", Overview).WithName("account.index");
        group.MapGet("/profile", Profile).WithName("account.profile");
        group.MapGet("/preferences", Profile).WithName("account.preferences");
        group
            .MapPut(
                "/profile",
                async (
                    ProfileInput input,
                    ClaimsPrincipal user,
                    AccountService svc,
                    CancellationToken ct
                ) => await svc.SaveProfileAsync(user.UserId(), input, ct)
            )
            .WithInertiaValidation()
            .WithName("account.profile.update");
        group
            .MapPut("/preferences", SavePreferences)
            .WithInertiaValidation()
            .WithName("account.preferences.update");
    }

    // Independent widgets, each on its own context, so they load together.
    static IResult Overview(ClaimsPrincipal user, AccountService svc)
    {
        var uid = user.UserId();
        return Render(
            "account/Index",
            new InertiaProps
            {
                ["stats"] = Prop(async ct => await svc.StatsAsync(uid, ct)).Parallel(),
                ["recentOrders"] = Prop(async ct => await svc.RecentOrdersAsync(uid, ct))
                    .Parallel(),
                ["nextInstallment"] = Defer(
                    async ct => await svc.NextInstallmentAsync(uid, ct),
                    "installment"
                ),
                ["openDeliveries"] = Defer(
                    async ct => await svc.OpenDeliveriesAsync(uid, ct),
                    "deliveries"
                ),
                ["unreadAlerts"] = Defer(
                    async ct => await svc.UnreadAlertsAsync(uid, ct),
                    "alerts"
                ),
            }
        );
    }

    static async Task<IResult> Profile(
        ClaimsPrincipal user,
        AccountService svc,
        CancellationToken ct
    )
    {
        var (profile, preferences) = await svc.ProfileAsync(user.UserId(), ct);
        return Render(
            "account/Preferences",
            new InertiaProps { ["profile"] = profile, ["preferences"] = preferences }
        );
    }

    static async Task<SaveResult> SavePreferences(
        PreferencesInput input,
        ClaimsPrincipal user,
        HttpContext ctx,
        AccountService svc,
        CancellationToken ct
    )
    {
        var result = await svc.SavePreferencesAsync(user.UserId(), input, ct);
        // Read by the inline script in app.html before first paint, so SSR pages do not flash the wrong theme.
        if (result.Errors is null)
            ctx.Response.Cookies.Append(
                "theme",
                input.Theme ?? "system",
                new CookieOptions
                {
                    MaxAge = TimeSpan.FromDays(365),
                    SameSite = SameSiteMode.Lax,
                    Path = "/",
                }
            );
        return result;
    }
}
