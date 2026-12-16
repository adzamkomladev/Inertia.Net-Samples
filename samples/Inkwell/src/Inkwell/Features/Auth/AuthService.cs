using System.Buffers.Text;
using System.ComponentModel.DataAnnotations;
using System.Text;
using Inertia.Net;
using Inkwell.Data;
using Inkwell.Infrastructure;
using Inkwell.Jobs;
using Microsoft.AspNetCore.Identity;

namespace Inkwell.Features.Auth;

public sealed class AuthService(
    AppDb db,
    UserManager<AppUser> users,
    SignInManager<AppUser> signIn,
    IJobOutbox jobs,
    TimeProvider time,
    IInertiaCache cache
)
{
    public async Task<Outcome> LoginAsync(LoginInput input, string? returnUrl)
    {
        var user = await users.FindByEmailAsync(input.Email);
        var result = user is null
            ? Microsoft.AspNetCore.Identity.SignInResult.Failed
            : await signIn.PasswordSignInAsync(
                user.UserName!,
                input.Password,
                input.Remember,
                lockoutOnFailure: true
            );
        if (result.IsLockedOut)
            return Outcome.Fail("email", "Too many failed attempts. Please try again later.");
        if (!result.Succeeded)
            return Outcome.Fail(
                "email",
                "That email and password don't match. Check both and try again."
            );
        return Outcome.RedirectTo(
            Microsoft.AspNetCore.Http.HttpResults.RedirectHttpResult.IsLocalUrl(returnUrl)
                ? returnUrl!
                : "/posts"
        );
    }

    public async Task<Outcome> RegisterAsync(RegisterInput input)
    {
        if (await users.FindByEmailAsync(input.Email) is not null)
            return Outcome.Fail("email", "This e-mail is already registered.");
        var user = new AppUser
        {
            UserName = input.Email,
            Email = input.Email,
            DisplayName = input.Name.Trim(),
            CreatedAt = time.GetUtcNow().UtcDateTime,
        };
        var created = await users.CreateAsync(user, input.Password);
        if (!created.Succeeded)
        {
            var errors = new Dictionary<string, string>();
            foreach (var e in created.Errors)
                errors.TryAdd(
                    e.Code.Contains("Email", StringComparison.Ordinal)
                    || e.Code.Contains("UserName", StringComparison.Ordinal)
                        ? "email"
                        : "password",
                    e.Description
                );
            return Outcome.Fail(errors);
        }

        await QueueVerificationAsync(user);
        await signIn.SignInAsync(user, isPersistent: true);
        return Outcome.FlashThenRedirect(
            "success",
            "Account created! Check your inbox to verify your e-mail.",
            "/email/verify"
        );
    }

    public async Task LogoutAsync() => await signIn.SignOutAsync();

    /// <summary>The address to show on the verify page, or the URL to redirect to when there is nothing to verify.</summary>
    public async Task<(string? Redirect, string? Email)> ShowVerificationAsync(
        AppUser? user,
        bool verifiedClaim
    )
    {
        if (user is null)
            return ("/login", null);
        if (!user.EmailConfirmed)
            return (null, user.Email!);
        // Verified on another device: this cookie still says email_verified=false, so re-issue it.
        if (!verifiedClaim)
            await signIn.RefreshSignInAsync(user);
        return ("/posts", null);
    }

    public async Task<Outcome> ConfirmEmailAsync(
        Guid userId,
        string token,
        Guid? viewerId,
        CancellationToken ct
    )
    {
        var user = await users.FindByIdAsync(userId.ToString());
        var confirmed = false;
        var alreadyVerified = user?.EmailConfirmed == true;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (user is not null)
        {
            try
            {
                confirmed =
                    user.EmailConfirmed
                    || (
                        await users.ConfirmEmailAsync(
                            user,
                            Encoding.UTF8.GetString(Base64Url.DecodeFromChars(token))
                        )
                    ).Succeeded;
            }
            catch (FormatException) { } // malformed token: treated as invalid
        }
        if (!confirmed)
            return Outcome.FlashThenRedirect(
                "error",
                "This verification link is invalid or has expired.",
                viewerId is null ? "/login" : "/email/verify"
            );

        if (!alreadyVerified)
            await jobs.StageAsync(
                db,
                Runwick.WorkflowStartIntent.For(new ReaderWelcome(userId), $"reader-{userId:N}"),
                ct
            );
        await tx.CommitAsync(ct);
        // The cookie still carries email_verified=false: re-issue it for the signed-in owner.
        if (viewerId == user!.Id)
            await signIn.RefreshSignInAsync(user);
        await AuthCache.InvalidateAsync(cache, user.Id, ct);
        return Outcome.FlashThenRedirect("success", "E-mail verified. Welcome!", "/posts");
    }

    public async Task<Outcome> SendVerificationAsync(AppUser? user)
    {
        if (user is null)
            return Outcome.RedirectTo("/login");
        if (user.EmailConfirmed)
            return Outcome.FlashBackTo("/posts", "info", "Your e-mail is already verified.");
        await QueueVerificationAsync(user);
        return Outcome.FlashBack("success", "Verification link sent.");
    }

    async Task QueueVerificationAsync(AppUser user)
    {
        // Unique while active per user (RunwickSetup): repeated clicks while one is pending send a single e-mail.
        await jobs.DispatchAsync(new SendVerificationEmail(user.Id));
    }
}
