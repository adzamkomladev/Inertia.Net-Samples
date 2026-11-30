using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using TechLandier.Data;
using TechLandier.Features;
using static TechLandier.Features.AuthMappers;

namespace TechLandier.Infrastructure;

/// The cookie-facing half of authentication; account logic lives in <see cref="AuthService"/>.
public static class AuthHttp
{
    public static async Task SignInAsync(
        HttpContext ctx,
        User user,
        string? avatarKey,
        bool persistent
    )
    {
        var principal = Principal(user, avatarKey);
        // The cookie handler writes the cookie but does not put the principal on the request; the inline next-page
        // render (login, register) and the antiforgery token it re-issues both read the request's user.
        ctx.User = principal;
        await ctx.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            principal,
            new AuthenticationProperties { IsPersistent = persistent }
        );
    }

    /// Runs on every authenticated request: drops cookies of deleted users and keeps the claims (verified, name, avatar, theme) fresh.
    public static async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var http = context.HttpContext;
        var principals = http.RequestServices.GetService<PrincipalCache>();
        var found = context.Principal?.UserIdOrNull() is { } id
            ? principals is null
                ? await http.RequestServices.GetRequiredService<AuthService>().FindAsync(id, http.RequestAborted)
                : await principals.GetAsync(
                    id,
                    async token => await http.RequestServices.GetRequiredService<AuthService>().FindAsync(id, token),
                    http.RequestAborted
                )
            : null;
        if (found is not { } account)
        {
            context.RejectPrincipal();
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        var fresh = Principal(account.User, account.AvatarKey);
        var current = context.Principal!;
        string?[] Snapshot(ClaimsPrincipal p) =>
            [
                .. new[]
                {
                    VerifiedClaim,
                    ClaimTypes.Name,
                    ClaimTypes.Email,
                    AvatarClaim,
                    ThemeClaim,
                }.Select(p.FindFirstValue),
                p.IsInRole("admin").ToString(),
            ];
        if (!Snapshot(current).SequenceEqual(Snapshot(fresh)))
        {
            context.ReplacePrincipal(fresh);
            context.ShouldRenew = true;
        }
    }

    public static SharedAuthDto SharedAuth(HttpContext ctx)
    {
        var user = ctx.User;
        if (user.UserIdOrNull() is not { } id)
            return new SharedAuthDto(null);
        return new SharedAuthDto(
            new SharedAuthUser(
                id,
                user.FindFirstValue(ClaimTypes.Name),
                user.FindFirstValue(ClaimTypes.Email),
                user.FindFirstValue(VerifiedClaim) == "true",
                user.FindFirstValue(ClaimTypes.Role) ?? "customer",
                user.FindFirstValue(AvatarClaim) is { } key
                    ? ctx.RequestServices.GetRequiredService<Storage>().Url(key)
                    : null,
                user.FindFirstValue(ThemeClaim) ?? "system"
            )
        );
    }
}

/// <summary>The signed-in user in the shared <c>auth</c> prop; typed for the generated TypeScript declarations.</summary>
public sealed record SharedAuthUser(
    Guid Id,
    string? Name,
    string? Email,
    bool Verified,
    string Role,
    string? AvatarUrl,
    string Theme
);

public sealed record SharedAuthDto(SharedAuthUser? User);
