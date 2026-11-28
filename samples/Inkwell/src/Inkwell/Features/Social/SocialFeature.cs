using System.Security.Claims;
using Inkwell.Features.Discovery;
using Inkwell.Features.Posts;
using Inkwell.Infrastructure;

namespace Inkwell.Features.Social;

public static class SocialFeature
{
    static readonly string[] Toggle = ["PUT", "DELETE"];

    public static void MapSocialEndpoints(this IEndpointRouteBuilder app)
    {
        void Map(string pattern, Delegate handler, bool verified = true)
        {
            var route = app.MapMethods(pattern, Toggle, handler)
                .RequireRateLimiting(RateLimits.Writes);
            if (verified)
                route.RequireAuthorization(AuthPolicies.Verified);
            else
                route.RequireAuthorization();
        }

        Map(
            "/posts/{id:guid}/like",
            async (Guid id, HttpContext ctx, SocialService social, CancellationToken ct) =>
                await Respond(
                    social.SetPostLikeAsync(id, ctx.User.UserId()!.Value, IsPut(ctx), ct),
                    ctx
                )
        );
        Map(
            "/posts/{id:guid}/bookmark",
            async (Guid id, HttpContext ctx, SocialService social, CancellationToken ct) =>
                await Respond(
                    social.SetBookmarkAsync(id, ctx.User.UserId()!.Value, IsPut(ctx), ct),
                    ctx
                ),
            verified: false
        );
        Map(
            "/posts/{id:guid}/repost",
            async (Guid id, HttpContext ctx, SocialService social, CancellationToken ct) =>
                await Respond(
                    social.SetRepostAsync(id, ctx.User.UserId()!.Value, IsPut(ctx), ct),
                    ctx
                )
        );
        Map(
            "/posts/{id:guid}/archive",
            async (Guid id, HttpContext ctx, SocialService social, CancellationToken ct) =>
                await Respond(
                    social.SetArchivedAsync(id, ctx.User.UserId()!.Value, IsPut(ctx), ct),
                    ctx
                ),
            verified: false
        );
        Map(
            "/comments/{id:guid}/like",
            async (Guid id, HttpContext ctx, SocialService social, CancellationToken ct) =>
                await Respond(
                    social.SetCommentLikeAsync(id, ctx.User.UserId()!.Value, IsPut(ctx), ct),
                    ctx
                )
        );
        Map(
            "/users/{id:guid}/follow",
            async Task<IResult> (
                Guid id,
                HttpContext ctx,
                SocialService social,
                CancellationToken ct
            ) =>
                id == ctx.User.UserId()
                    ? Results.BadRequest("You cannot follow yourself.")
                    : (
                        await social.SetFollowAsync(id, ctx.User.UserId()!.Value, IsPut(ctx), ct)
                    ).Respond(ctx),
            verified: false
        );

        app.MapGet(
                "/me/posts",
                async (
                    CursorRequest cursor,
                    SocialService social,
                    ClaimsPrincipal user,
                    CancellationToken ct
                ) => await Timeline("mine", "My posts", cursor, null, social, user, ct)
            )
            .RequireAuthorization()
            .WithName("feed.mine");
        app.MapGet(
                "/me/archives",
                async (
                    CursorRequest cursor,
                    SocialService social,
                    ClaimsPrincipal user,
                    CancellationToken ct
                ) => await Timeline("archives", "Archives", cursor, null, social, user, ct)
            )
            .RequireAuthorization()
            .WithName("feed.archives");
        app.MapGet(
                "/bookmarks",
                async (
                    CursorRequest cursor,
                    SocialService social,
                    ClaimsPrincipal user,
                    CancellationToken ct
                ) => await Timeline("bookmarks", "Bookmarks", cursor, null, social, user, ct)
            )
            .RequireAuthorization()
            .WithName("bookmarks.index");
        app.MapGet("/feed", RankedFeed).RequireAuthorization().WithName("feed.index");
        app.MapGet("/users", UsersDirectory).WithName("users.index");
        app.MapGet("/users/{id:guid}", UserProfile).WithName("users.show");
    }

    static bool IsPut(HttpContext ctx) => HttpMethods.IsPut(ctx.Request.Method);

    static async Task<IResult> Respond(Task<Outcome> outcome, HttpContext ctx) =>
        (await outcome).Respond(ctx);

    static async Task<IResult> RankedFeed(
        string? mode,
        CursorRequest cursor,
        SocialService social,
        ClaimsPrincipal user,
        CancellationToken ct
    )
    {
        if (mode is not (null or "for-you" or "following"))
            return Results.BadRequest("Invalid feed mode.");
        try
        {
            var following = mode == "following";
            var page = await social.RankedFeedAsync(
                user.UserId()!.Value,
                following ? DiscoveryFeedMode.FollowingInterests : DiscoveryFeedMode.ForYou,
                cursor,
                ct
            );
            return FeedPage(
                page,
                following ? "following" : "for-you",
                following ? "Following interests" : "For you"
            );
        }
        catch (ArgumentException)
        {
            return Results.BadRequest("Invalid feed cursor.");
        }
        catch (KeyNotFoundException)
        {
            return Results.StatusCode(StatusCodes.Status410Gone);
        }
    }

    static async Task<IResult> UsersDirectory(
        string? q,
        CursorRequest cursor,
        SocialService social,
        ClaimsPrincipal user,
        CancellationToken ct
    )
    {
        var page = await social.UsersDirectoryAsync(user.UserId(), q, cursor, ct);
        return Render(new UsersIndexPage(Scroll(page, "data"), new SearchFilters(q ?? "")));
    }

    static async Task<IResult> UserProfile(
        Guid id,
        CursorRequest cursor,
        SocialService social,
        ClaimsPrincipal user,
        CancellationToken ct
    )
    {
        // The route already knows the subject id; load the profile and its timeline together.
        var profileTask = social.ProfileAsync(user.UserId(), id, ct);
        var pageTask = social.TimelineAsync(
            user.UserId(),
            "user",
            cursor,
            profile: null,
            ct,
            subjectId: id
        );
        await Task.WhenAll(profileTask, pageTask);
        var profile = await profileTask;
        if (profile is null)
            return Results.NotFound();
        var page = await pageTask;
        return Render(
            "Users/Show",
            new InertiaProps { ["user"] = profile, ["posts"] = Scroll(page, "data") }
        );
    }

    static async Task<IResult> Timeline(
        string mode,
        string title,
        CursorRequest cursor,
        UserSummary? profile,
        SocialService social,
        ClaimsPrincipal user,
        CancellationToken ct
    )
    {
        var page = await social.TimelineAsync(user.UserId(), mode, cursor, profile, ct);
        if (profile is null)
            return FeedPage(page, mode, title);
        return Render(
            "Users/Show",
            new InertiaProps { ["user"] = profile, ["posts"] = Scroll(page, "data") }
        );
    }

    static IResult FeedPage(CursorPage<PostCardDto> page, string mode, string title) =>
        Render(new FeedIndexPage(Scroll(page, "data"), mode, title, new SearchFilters("")));
}
