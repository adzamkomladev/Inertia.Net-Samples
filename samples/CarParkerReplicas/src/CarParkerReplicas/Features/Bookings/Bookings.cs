using System.Security.Claims;
using CarParker.Features.Alerts;
using CarParker.Features.Insurance;
using CarParker.Features.Lots;
using CarParker.Infrastructure;

namespace CarParker.Features.Bookings;

/// <summary>Customer console: /account overview, bookings, payments, insurance and alerts.</summary>
public static class Bookings
{
    public static void MapBookings(this IEndpointRouteBuilder app)
    {
        app.MapPost(
                "/notifications/read-all",
                async (AlertsService svc, ClaimsPrincipal user, CancellationToken ct) =>
                {
                    await svc.MarkAllReadAsync(user.UserId(), ct);
                    return Back();
                }
            )
            .RequireAuthorization()
            .WithName("notifications.read-all");
        var account = app.MapGroup("/account").RequireAuthorization("verified");
        account.MapGet("/", AccountAsync).WithName("account.index");
        // ?view=upcoming (default) | past: each list pages on the server in its own order.
        account
            .MapGet(
                "/bookings",
                (string? view, PageRequest page, ClaimsPrincipal user) =>
                {
                    var past = string.Equals(view, "past", StringComparison.OrdinalIgnoreCase);
                    var id = user.UserId();
                    var name = past ? "past" : "upcoming";
                    // One read builds all three props; each is cached on its own key so a partial reload of one does not need the others.
                    async Task<BookingsPage> Load(BookingsService svc, CancellationToken ct) =>
                        await svc.ListAsync(id, past, page, ct);
                    InertiaProp Cached<T>(string prop, Func<BookingsPage, T> pick)
                    {
                        async Task<T> Pick(BookingsService svc, CancellationToken ct) => pick(await Load(svc, ct));
                        return Prop<BookingsService, T>(Pick)
                            .Cache($"bookings:{id}:{name}:{page.Page}:{prop}", PageCache.FreshFor, PageCache.StaleFor, [PageCache.UserTag(id)]);
                    }
                    return Render(
                        "account/Bookings",
                        new InertiaProps
                        {
                            ["bookings"] = Cached("bookings", d => d.Bookings),
                            ["page"] = Cached("page", d => d.Page),
                            ["hasMore"] = Cached("hasMore", d => d.HasMore),
                            ["view"] = name,
                        }
                    );
                }
            )
            .WithName("account.bookings.index");
        account
            .MapPost(
                "/bookings",
                async (
                    BookingInput input,
                    BookingsService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) =>
                {
                    var outcome = await svc.CreateAsync(input, user.UserId(), ct);
                    // Playbook: a booked reservation renders the customer's booking page inline instead of redirecting and
                    // visiting it again. Errors, non-Inertia posts and other outcomes keep the mapped response.
                    if (
                        outcome is { Errors: null, Redirect: not null }
                        && outcome.Redirect.StartsWith(
                            "/account/bookings/",
                            StringComparison.Ordinal
                        )
                        && Guid.TryParse(
                            outcome.Redirect["/account/bookings/".Length..],
                            out var bookingId
                        )
                        && ctx.InertiaRequest().IsInertia
                    )
                    {
                        if (outcome.Flash is { } flash)
                            ctx.Inertia().Flash("toast", flash);
                        PageUrl.Next(ctx, outcome.Redirect);
                        PageUrl.RefreshXsrf(ctx);
                        return await RenderBookingDetailAsync(bookingId, svc, user, ctx, ct);
                    }
                    return outcome.ToResult(ctx);
                }
            )
            .WithInertiaPrecognition()
            .RequireRateLimiting("bookings")
            .WithName("account.bookings.store");
        account.MapGet("/bookings/{id:guid}", BookingAsync).WithName("account.bookings.show");
        account
            .MapPost(
                "/bookings/{id:guid}/cancel",
                async (
                    Guid id,
                    BookingsService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.CancelAsync(id, user.UserId(), user.IsAdmin(), ct)).ToResult(ctx)
            )
            .WithName("account.bookings.cancel");
        account
            .MapPost(
                "/bookings/{id:guid}/pay",
                async (
                    Guid id,
                    PayInput input,
                    BookingsService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) =>
                    (await svc.PayAsync(id, input, user.UserId(), user.IsAdmin(), ct)).ToResult(ctx)
            )
            .WithName("account.bookings.pay");
        account.MapGet("/payments", PaymentsAsync).WithName("account.payments");
        account
            .MapGet(
                "/insurance",
                async (InsuranceService svc, ClaimsPrincipal user, CancellationToken ct) =>
                {
                    var page = await svc.CustomerPageAsync(user.UserId(), ct);
                    return Render(
                        "account/Insurance",
                        new InertiaProps { ["policies"] = page.Policies, ["claims"] = page.Claims }
                    );
                }
            )
            .WithName("account.insurance");
        account
            .MapPost(
                "/insurance/{policyId:guid}/claims",
                async (
                    Guid policyId,
                    ClaimInput input,
                    InsuranceService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.CreateClaimAsync(policyId, input, user.UserId(), ct)).ToResult(ctx)
            )
            .WithName("account.insurance.claims.store");
        account
            .MapGet(
                "/alerts",
                async (AlertsService svc, ClaimsPrincipal user, CancellationToken ct) =>
                    Render(
                        "account/Alerts",
                        new InertiaProps
                        {
                            ["alerts"] = Live(
                                (await svc.ListAsync(user.UserId(), ct)).Select(AlertsMappers.Row),
                                AlertEvents.Created(user.UserId())
                            ),
                        }
                    )
            )
            .WithName("account.alerts");
        account
            .MapPost(
                "/alerts/read",
                async (Guid[] ids, AlertsService svc, ClaimsPrincipal user, CancellationToken ct) =>
                {
                    await svc.MarkReadAsync(user.UserId(), ids, ct);
                    return Back().WithFlash("toast", new Toast("success", "All caught up."));
                }
            )
            .WithName("account.alerts.read");
    }

    /// <summary>The account overview costs ten reads. It is cached per customer (fresh ten seconds) and dropped when that customer
    /// books, pays or cancels. <c>lots</c> (the lots they booked) is part of the page contract, so it is its own cached prop.</summary>
    static IResult AccountAsync(ClaimsPrincipal user)
    {
        var id = user.UserId();
        async Task<AccountData> Load(BookingsService svc, CancellationToken ct) =>
            await svc.AccountAsync(id, ct);
        async Task<List<LotOption>> LoadLots(BookingsService svc, CancellationToken ct) =>
            await svc.BookedLotsAsync(id, ct);
        return Render(
            "account/Index",
            new InertiaProps
            {
                ["account"] = Prop<BookingsService, AccountData>(Load)
                    .Cache($"account:{id}", PageCache.FreshFor, PageCache.StaleFor, [PageCache.UserTag(id)]),
                ["lots"] = Prop<BookingsService, List<LotOption>>(LoadLots)
                    .Cache($"account:{id}:lots", PageCache.FreshFor, PageCache.StaleFor, [PageCache.UserTag(id)]),
            }
        );
    }

    static async Task<IResult> PaymentsAsync(
        PageRequest request,
        BookingsService svc,
        ClaimsPrincipal user,
        CancellationToken ct
    )
    {
        var page = await svc.PaymentsAsync(user.UserId(), request, ct);
        return Render(
            "account/Payments",
            new InertiaProps
            {
                ["payments"] = page.Payments,
                ["refunds"] = page.Refunds,
                ["page"] = page.Page,
                ["hasMore"] = page.HasMore,
            }
        );
    }

    static async Task<IResult> BookingAsync(
        Guid id,
        BookingsService svc,
        ClaimsPrincipal user,
        HttpContext ctx,
        CancellationToken ct
    ) => await RenderBookingDetailAsync(id, svc, user, ctx, ct);

    /// <summary>The booking page render shared by GET /account/bookings/{id} and the booking POST, which renders it inline.</summary>
    internal static async Task<IResult> RenderBookingDetailAsync(
        Guid id,
        BookingsService svc,
        ClaimsPrincipal user,
        HttpContext ctx,
        CancellationToken ct
    )
    {
        var (detail, failure) = await svc.DetailAsync(id, user.UserId(), user.IsAdmin(), ct);
        if (detail is null)
            return failure!.ToResult(ctx);
        return Render(
            "account/Booking",
            new InertiaProps
            {
                ["booking"] = detail.View,
                ["payment"] = detail.Payment,
                ["refund"] = detail.Refund,
                ["sessions"] = detail.Sessions,
                ["policy"] = detail.Policy,
                ["cancelPreview"] = detail.Cancel,
            }
        );
    }
}
