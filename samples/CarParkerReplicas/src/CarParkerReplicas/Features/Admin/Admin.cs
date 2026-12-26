using System.Security.Claims;
using CarParker.Features.Analytics;
using CarParker.Features.Bookings;
using CarParker.Features.Guard;
using CarParker.Features.Insurance;
using CarParker.Features.Lots;
using CarParker.Infrastructure;

namespace CarParker.Features.Admin;

/// <summary>Admin console: overview, lots and spot overrides, bookings, sessions, refunds, insurance, incidents, users, analytics.</summary>
public static class Admin
{
    public static void MapAdmin(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin").RequireAuthorization("admin");
        admin.MapGet("/", OverviewAsync).WithName("admin.index");
        admin
            .MapGet(
                "/team",
                async (TeamService svc, CancellationToken ct) =>
                    Render(
                        "admin/Team",
                        new InertiaProps { ["members"] = await svc.MembersAsync(ct) }
                    )
            )
            .WithName("admin.team");
        admin
            .MapPost(
                "/team",
                async (TeamInput input, TeamService svc, HttpContext ctx, CancellationToken ct) =>
                    (await svc.CreateAsync(input, ct)).ToResult(ctx)
            )
            .WithName("admin.team.store");
        admin
            .MapPost(
                "/team/{id:guid}/remove",
                async (
                    Guid id,
                    TeamService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.RemoveAsync(id, user.UserId(), ct)).ToResult(ctx)
            )
            .WithName("admin.team.remove");
        admin
            .MapGet(
                "/lots",
                async (AdminService svc, CancellationToken ct) =>
                    Render("admin/Lots", new InertiaProps { ["lots"] = await svc.LotsAsync(ct) })
            )
            .WithName("admin.lots.index");
        admin
            .MapPost("/lots", CreateLotAsync)
            .WithInertiaPrecognition()
            .RequireRateLimiting("writes")
            .WithName("admin.lots.store");
        admin.MapGet("/lots/{id:guid}", LotAsync).WithName("admin.lots.show");
        admin
            .MapPut(
                "/lots/{id:guid}",
                async (
                    Guid id,
                    LotInput input,
                    AdminService svc,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.UpdateLotAsync(id, input, ct)).ToResult(ctx)
            )
            .WithInertiaPrecognition()
            .RequireRateLimiting("writes")
            .WithName("admin.lots.update");
        admin
            .MapPost(
                "/lots/{id:guid}/spots/{spotId:guid}/override",
                async (
                    Guid id,
                    Guid spotId,
                    SpotOverrideInput input,
                    AdminService svc,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.OverrideSpotAsync(id, spotId, input, ct)).ToResult(ctx)
            )
            .RequireRateLimiting("writes")
            .WithName("admin.lots.spots.override");

        admin.MapGet("/bookings", BookingsAsync).WithName("admin.bookings.index");
        admin.MapGet("/bookings/{id:guid}", BookingAsync).WithName("admin.bookings.show");
        admin
            .MapPost(
                "/bookings/{id:guid}/cancel",
                async (
                    Guid id,
                    BookingsService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.CancelAsync(id, user.UserId(), isAdmin: true, ct)).ToResult(ctx)
            )
            .WithName("admin.bookings.cancel");
        admin.MapGet("/sessions", SessionsAsync).WithName("admin.sessions.index");
        admin
            .MapPost(
                "/sessions/{id:guid}/force-close",
                async (
                    Guid id,
                    string? note,
                    GuardService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.ForceCloseAsync(id, note, user.UserId(), ct)).ToResult(ctx)
            )
            .WithName("admin.sessions.force-close");

        admin.MapGet("/refunds", RefundsAsync).WithName("admin.refunds.index");
        admin
            .MapPost(
                "/refunds/{id:guid}/approve",
                async (
                    Guid id,
                    RefundDecisionInput input,
                    AdminService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.ApproveRefundAsync(id, input, user.UserId(), ct)).ToResult(ctx)
            )
            .WithName("admin.refunds.approve");
        admin
            .MapPost(
                "/refunds/{id:guid}/pay",
                async (Guid id, AdminService svc, HttpContext ctx, CancellationToken ct) =>
                    (await svc.PayRefundAsync(id, ct)).ToResult(ctx)
            )
            .WithName("admin.refunds.pay");
        admin
            .MapPost(
                "/refunds/{id:guid}/reject",
                async (
                    Guid id,
                    RefundDecisionInput input,
                    AdminService svc,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.RejectRefundAsync(id, input, ct)).ToResult(ctx)
            )
            .WithName("admin.refunds.reject");

        admin
            .MapGet(
                "/insurance",
                async (
                    int? policiesPage,
                    int? claimsPage,
                    InsuranceService svc,
                    CancellationToken ct
                ) =>
                {
                    var data = await svc.AdminPageAsync(policiesPage ?? 1, claimsPage ?? 1, ct);
                    var board = StaffEvents.Board();
                    return Render(
                        "admin/Insurance",
                        new InertiaProps
                        {
                            ["policies"] = Live(data.Policies, board),
                            ["policiesPage"] = data.PoliciesPage,
                            ["policiesHasMore"] = data.PoliciesHasMore,
                            ["claims"] = Live(data.Claims, board),
                            ["claimsPage"] = data.ClaimsPage,
                            ["claimsHasMore"] = data.ClaimsHasMore,
                        }
                    );
                }
            )
            .WithName("admin.insurance");
        admin
            .MapGet(
                "/claims/{id:guid}",
                async (Guid id, InsuranceService svc, CancellationToken ct) =>
                    await svc.AdminClaimAsync(id, ct) is { } detail
                        ? Render("admin/Claim", new InertiaProps { ["detail"] = detail })
                        : HttpExtensions.NotFoundPage()
            )
            .WithName("admin.claims.show");
        admin
            .MapPost(
                "/claims/{id:guid}/approve",
                async (
                    Guid id,
                    ClaimDecisionInput input,
                    InsuranceService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.ApproveClaimAsync(id, input, user.UserId(), ct)).ToResult(ctx)
            )
            .WithName("admin.claims.approve");
        admin
            .MapPost(
                "/claims/{id:guid}/pay",
                async (
                    Guid id,
                    InsuranceService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.PayClaimAsync(id, user.UserId(), ct)).ToResult(ctx)
            )
            .WithName("admin.claims.pay");
        admin
            .MapPost(
                "/claims/{id:guid}/reject",
                async (
                    Guid id,
                    ClaimDecisionInput input,
                    InsuranceService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.RejectClaimAsync(id, input, user.UserId(), ct)).ToResult(ctx)
            )
            .WithName("admin.claims.reject");

        admin.MapGet("/incidents", IncidentsAsync).WithName("admin.incidents");
        admin
            .MapGet(
                "/users",
                async (
                    string? q,
                    string? role,
                    PageRequest page,
                    AdminService svc,
                    CancellationToken ct
                ) =>
                {
                    var users = await svc.UsersAsync(q, role, page, ct);
                    return Render(
                        "admin/Users",
                        new InertiaProps
                        {
                            ["users"] = users.Data,
                            ["page"] = users.Page,
                            ["hasMore"] = users.HasMore,
                            ["query"] = q ?? "",
                            ["roleFilter"] = role ?? "",
                        }
                    );
                }
            )
            .WithName("admin.users.index");
        admin
            .MapPost(
                "/users",
                async (TeamInput input, TeamService svc, HttpContext ctx, CancellationToken ct) =>
                    (await svc.CreateCustomerAsync(input, ct)).ToResult(ctx)
            )
            .RequireRateLimiting("writes")
            .WithName("admin.users.store");
        admin
            .MapGet(
                "/users/{id:guid}",
                async (Guid id, AdminService svc, CancellationToken ct) =>
                    await svc.UserAsync(id, ct) is { } detail
                        ? Render("admin/User", new InertiaProps { ["detail"] = detail })
                        : HttpExtensions.NotFoundPage()
            )
            .WithName("admin.users.show");
        admin
            .MapPost(
                "/users/{id:guid}/verify",
                async (Guid id, AdminService svc, HttpContext ctx, CancellationToken ct) =>
                    (await svc.ToggleVerifyAsync(id, ct)).ToResult(ctx)
            )
            .WithName("admin.users.verify");
        admin.MapGet("/analytics", AnalyticsAsync).WithName("admin.analytics");
    }

    /// <summary>The overview is the same for every admin and costs eleven reads, so one cached copy serves them all (fresh ten
    /// seconds, dropped by booking, payment, check-in and refund activity); the live board event still refreshes it on change.</summary>
    static async Task<AdminOverviewProp> LoadOverviewAsync(
        AdminService svc,
        CancellationToken ct
    ) => AdminOverviewProp.From(await svc.OverviewAsync(ct));

    static IResult OverviewAsync() =>
        Render(
            "admin/Index",
            new InertiaProps
            {
                ["overview"] = Prop<AdminService, AdminOverviewProp>(LoadOverviewAsync)
                    .Cache(
                        "admin:overview",
                        PageCache.FreshFor,
                        PageCache.StaleFor,
                        [PageCache.AdminTag]
                    )
                    .Live(StaffEvents.Board()),
            }
        );

    static async Task<IResult> CreateLotAsync(
        LotInput input,
        AdminService svc,
        HttpContext ctx,
        CancellationToken ct
    )
    {
        if (
            LotHours.Error(input.Open24Hours, input.Opens, input.Closes, input.TimeZoneId) is
            { } error
        )
            return Back().WithErrors(new Dictionary<string, string> { ["opens"] = error });
        var lot = await svc.CreateLotAsync(input, ct);
        ctx.Inertia()
            .Flash(
                "toast",
                new Toast("success", $"Lot {lot.Name} created with a fresh A–D spot grid.")
            );
        return Results.Redirect($"/admin/lots/{lot.Id}");
    }

    static async Task<IResult> LotAsync(Guid id, AdminService svc, CancellationToken ct)
    {
        var data = await svc.LotAsync(id, ct);
        return data is null
            ? HttpExtensions.NotFoundPage()
            : Render(
                "admin/Lot",
                new InertiaProps
                {
                    ["lot"] = data.Lot,
                    ["spots"] = data.Spots,
                    ["upcoming"] = data.Upcoming,
                }
            );
    }

    /// <summary>Plain status-filtered pages are cached (the key carries status and page); a text search is the long tail and stays live.</summary>
    static async Task<IResult> BookingsAsync(
        string? status,
        string? q,
        PageRequest page,
        AdminService svc,
        CancellationToken ct
    )
    {
        static object[] Rows(AdminBookingsPage d) =>
            [
                .. d.Data.Select(r => new
                {
                    r.View.Id,
                    r.View.LotName,
                    r.View.SpotLabel,
                    r.View.Status,
                    r.View.TotalCents,
                    r.View.WindowType,
                    r.View.StartAtUtc,
                    r.View.EndAtUtc,
                    r.View.Note,
                    r.View.PlateNo,
                    r.View.Occurrences,
                    r.View.LotTimeZoneId,
                    userName = r.UserName,
                    userEmail = r.UserEmail,
                }),
            ];

        if (!string.IsNullOrWhiteSpace(q))
        {
            var result = await svc.BookingsAsync(status, ct, q, page);
            return Render(
                "admin/Bookings",
                new InertiaProps
                {
                    ["bookings"] = Live(Rows(result), StaffEvents.Board()),
                    ["page"] = result.Page,
                    ["hasMore"] = result.HasMore,
                    ["statusFilter"] = status,
                    ["query"] = q ?? "",
                }
            );
        }

        var shared = new Shared<AdminService, AdminBookingsPage>(
            async (service, token) => await service.BookingsAsync(status, token, null, page)
        );
        var key = $"admin:bookings:{status}:{page.Page}";
        return Render(
            "admin/Bookings",
            new InertiaProps
            {
                ["bookings"] = shared
                    .Part(
                        Rows,
                        $"{key}:rows",
                        PageCache.FreshFor,
                        PageCache.StaleFor,
                        PageCache.AdminTag
                    )
                    .Live(StaffEvents.Board()),
                ["page"] = shared.Part(
                    d => d.Page,
                    $"{key}:page",
                    PageCache.FreshFor,
                    PageCache.StaleFor,
                    PageCache.AdminTag
                ),
                ["hasMore"] = shared.Part(
                    d => d.HasMore,
                    $"{key}:more",
                    PageCache.FreshFor,
                    PageCache.StaleFor,
                    PageCache.AdminTag
                ),
                ["statusFilter"] = status,
                ["query"] = "",
            }
        );
    }

    static async Task<IResult> BookingAsync(Guid id, AdminService svc, CancellationToken ct)
    {
        var data = await svc.BookingAsync(id, ct);
        if (data is null)
            return HttpExtensions.NotFoundPage();
        var view = data.View;
        return Render(
            "admin/Booking",
            new InertiaProps
            {
                ["booking"] = new
                {
                    view.Id,
                    view.LotName,
                    view.SpotLabel,
                    view.Status,
                    view.WindowType,
                    view.TotalCents,
                    view.ParkingCents,
                    view.InsuranceCents,
                    view.StartAtUtc,
                    view.EndAtUtc,
                    view.Note,
                    view.CreatedAt,
                    view.CancelledAt,
                    view.Occurrences,
                    view.Pattern,
                    view.PlateNo,
                    view.OccurrenceCount,
                    view.LotTimeZoneId,
                    user = data.User,
                },
            }
        );
    }

    static async Task<IResult> SessionsAsync(
        string? q,
        int? openPage,
        int? exitedPage,
        AdminService svc,
        CancellationToken ct
    )
    {
        var data = await svc.SessionsAsync(ct, q, openPage ?? 1, exitedPage ?? 1);
        var board = StaffEvents.Board();
        return Render(
            "admin/Sessions",
            new InertiaProps
            {
                ["openSessions"] = Live(data.Open, board),
                ["openPage"] = data.OpenPage,
                ["openHasMore"] = data.OpenHasMore,
                ["openCount"] = data.OpenCount,
                ["exitedSessions"] = Live(data.Exited, board),
                ["exitedPage"] = data.ExitedPage,
                ["exitedHasMore"] = data.ExitedHasMore,
                ["exitedCount"] = data.ExitedCount,
                ["query"] = q ?? "",
            }
        );
    }

    static async Task<IResult> RefundsAsync(
        int? pendingPage,
        int? decidedPage,
        AdminService svc,
        CancellationToken ct
    )
    {
        var data = await svc.RefundsAsync(pendingPage ?? 1, decidedPage ?? 1, ct);
        var board = StaffEvents.Board();
        return Render(
            "admin/Refunds",
            new InertiaProps
            {
                ["pending"] = Live(data.Pending, board),
                ["pendingPage"] = data.PendingPage,
                ["pendingHasMore"] = data.PendingHasMore,
                ["decided"] = Live(data.Decided, board),
                ["decidedPage"] = data.DecidedPage,
                ["decidedHasMore"] = data.DecidedHasMore,
            }
        );
    }

    static async Task<IResult> IncidentsAsync(
        Guid? lot,
        string? status,
        string? q,
        PageRequest page,
        GuardService svc,
        CancellationToken ct
    )
    {
        var result = await svc.IncidentsPageAsync(lot, status, q, page, ct);
        return Render(
            "admin/Incidents",
            new InertiaProps
            {
                ["lots"] = result.Lots,
                ["filterLot"] = lot,
                ["filterStatus"] = status,
                ["query"] = q ?? "",
                ["incidents"] = Live(result.Incidents, StaffEvents.Board()),
                ["page"] = result.Page,
                ["hasMore"] = result.HasMore,
                ["kinds"] = GuardService.IncidentKinds,
            }
        );
    }

    /// <summary>The four analytics props are independent reads (the Mongo driver is thread-safe), so each group loads in parallel
    /// and is cached for a minute. Keys carry every input: lot, range and prop.</summary>
    static async Task<IResult> AnalyticsAsync(
        Guid? lot,
        int? days,
        LotsService lots,
        LotAnalyticsService analytics,
        CancellationToken ct
    )
    {
        var range = days is 7 or 30 or 90 ? days.Value : 30;
        var lotId = lot ?? Guid.Empty;
        string Key(string prop) => $"analytics:{lotId}:{range}:{prop}";
        return Render(
            "admin/Analytics",
            new InertiaProps
            {
                ["days"] = range,
                ["lotFilter"] = lotId,
                ["lots"] = LotsMappers.OptionsFor(await lots.ActiveAsync(ct)),
                ["kpis"] = Defer(async c => await analytics.KpisAsync(lotId, range, c), "kpis")
                    .Cache(
                        Key("kpis"),
                        AnalyticsCache.FreshFor,
                        AnalyticsCache.StaleFor,
                        AnalyticsCache.KpiTags(lotId)
                    )
                    .SendWhenCached()
                    .Timeout(TimeSpan.FromSeconds(5))
                    .Parallel()
                    .Live(StaffEvents.Board()),
                ["series"] = Defer(
                        async c => await analytics.SeriesAsync(lotId, range, c),
                        "charts"
                    )
                    .Cache(
                        Key("series"),
                        AnalyticsCache.FreshFor,
                        AnalyticsCache.StaleFor,
                        [AnalyticsCache.RollupTag]
                    )
                    .Timeout(TimeSpan.FromSeconds(5))
                    .Parallel()
                    .Live(StaffEvents.Board()),
                ["topLots"] = Defer(analytics.TopLotsAsync, "charts")
                    .Cache(
                        Key("topLots"),
                        AnalyticsCache.FreshFor,
                        AnalyticsCache.StaleFor,
                        [AnalyticsCache.RollupTag]
                    )
                    .Timeout(TimeSpan.FromSeconds(5))
                    .Parallel()
                    .Live(StaffEvents.Board()),
                ["refundMix"] = Defer(analytics.RefundMixAsync, "charts")
                    .Cache(
                        Key("refunds"),
                        AnalyticsCache.FreshFor,
                        AnalyticsCache.StaleFor,
                        [AnalyticsCache.RefundsTag]
                    )
                    .Timeout(TimeSpan.FromSeconds(5))
                    .Parallel()
                    .Live(StaffEvents.Board()),
            }
        );
    }
}
