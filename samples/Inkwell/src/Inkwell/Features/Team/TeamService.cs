using System.ComponentModel.DataAnnotations;
using Inertia.Net;
using Inkwell.Data;
using Inkwell.Features.Auth;
using Inkwell.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Inkwell.Features.Team;

public sealed class TeamService(AppDb db, UserManager<AppUser> users, IInertiaCache cache)
{
    public async Task<List<TeamMember>> MembersAsync(CancellationToken ct) =>
        await db
            .Users.AsNoTracking()
            .Where(u => u.IsAdmin)
            .OrderBy(u => u.DisplayName)
            .Select(u => new TeamMember(u.Id, u.DisplayName, u.Email!))
            .ToListAsync(ct);

    public async Task<Outcome> CreateAsync(TeamInput input, CancellationToken ct = default)
    {
        if (input.Name?.Trim() is not { Length: >= 2 and <= 80 } name)
            return Outcome.Fail("name", "Enter a name between 2 and 80 characters.");
        if (
            input.Email?.Trim().ToLowerInvariant() is not { Length: <= 254 } email
            || !new EmailAddressAttribute().IsValid(email)
        )
            return Outcome.Fail("email", "Enter a valid email.");
        if (input.Password is not { Length: >= 12 and <= 128 })
            return Outcome.Fail("password", "Use a password between 12 and 128 characters.");
        if (await users.FindByEmailAsync(email) is not null)
            return Outcome.Fail("email", "This email already has an account.");
        var user = new AppUser
        {
            UserName = email,
            Email = email,
            DisplayName = name,
            IsAdmin = true,
            EmailConfirmed = true,
            CreatedAt = DateTime.UtcNow,
        };
        var result = await users.CreateAsync(user, input.Password);
        if (result.Succeeded)
            await AuthCache.InvalidateAsync(cache, user.Id, ct);
        return result.Succeeded
            ? Outcome.FlashBack("success", "Administrator created.")
            : Outcome.Fail("email", string.Join(" ", result.Errors.Select(e => e.Description)));
    }

    /// <summary>Gives an existing, verified writer admin access; their account, posts and followers are unchanged.</summary>
    public async Task<Outcome> PromoteAsync(PromoteInput input, CancellationToken ct = default)
    {
        if (
            input.Email?.Trim().ToLowerInvariant() is not { Length: > 0 and <= 254 } email
            || !new EmailAddressAttribute().IsValid(email)
        )
            return Outcome.Fail("email", "Enter the email the writer signs in with.");
        var user = await users.FindByEmailAsync(email);
        if (user is null)
            return Outcome.Fail(
                "email",
                "No writer uses this email. Create a new account instead."
            );
        if (user.IsAdmin)
            return Outcome.Fail("email", $"{user.DisplayName} is already an administrator.");
        if (!user.EmailConfirmed)
            return Outcome.Fail("email", $"{user.DisplayName} has not verified their email yet.");
        user.IsAdmin = true;
        var result = await users.UpdateAsync(user);
        if (result.Succeeded)
            await AuthCache.InvalidateAsync(cache, user.Id, ct);
        return result.Succeeded
            ? Outcome.FlashBack("success", $"{user.DisplayName} is now an administrator.")
            : Outcome.Fail("email", "Account changed. Reload and try again.");
    }

    public async Task<Outcome> RemoveAsync(Guid id, Guid actor, CancellationToken ct)
    {
        if (id == actor)
            return Outcome.Fail("role", "You cannot remove your own admin access.");
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null || !user.IsAdmin)
            return Outcome.Missing();
        user.IsAdmin = false;
        var result = await users.UpdateAsync(user);
        if (result.Succeeded)
            await AuthCache.InvalidateAsync(cache, id, ct);
        return result.Succeeded
            ? Outcome.FlashBack("success", "Admin access removed; author account preserved.")
            : Outcome.Fail("role", "Account changed. Reload and try again.");
    }
}
