using System.Security.Claims;
using CarParker.Features.Bookings;
using CarParker.Features.Lots;
using CarParker.Infrastructure;

namespace CarParker.Features.Guard;

/// <summary>The scanner console: lot picker, live grid, today's queue, check-in/out, board and incidents.</summary>
public static class Guard
{
    public static void MapGuard(this IEndpointRouteBuilder app)
    {
        var guard = app.MapGroup("/guard").RequireAuthorization("guard");
        guard.MapGet("/", ConsoleAsync).WithName("guard.console");
        guard
            .MapPost(
                "/check-in",
                async (
                    CheckInOutInput input,
                    GuardService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.CheckInAsync(input, user.UserId(), ct)).ToResult(ctx)
            )
            .WithName("guard.check-in");
        guard
            .MapPost(
                "/check-out",
                async (
                    CheckInOutInput input,
                    GuardService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.CheckOutAsync(input, user.UserId(), ct)).ToResult(ctx)
            )
            .WithName("guard.check-out");
        guard
            .MapPost(
                "/sessions/{sessionId:guid}/resolve",
                async (
                    Guid sessionId,
                    string? note,
                    GuardService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) =>
                    (await svc.ResolveOverstayAsync(sessionId, note, user.UserId(), ct)).ToResult(
                        ctx
                    )
            )
            .WithName("guard.sessions.resolve");
        guard.MapGet("/board", BoardAsync).WithName("guard.board");
        guard.MapGet("/incidents", IncidentsAsync).WithName("guard.incidents");
        guard
            .MapPost(
                "/incidents",
                async (
                    IncidentInput input,
                    GuardService svc,
                    ClaimsPrincipal user,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.CreateIncidentAsync(input, user.UserId(), ct)).ToResult(ctx)
            )
            .WithName("guard.incidents.store");
        guard
            .MapPost(
                "/incidents/{id:guid}/resolve",
                async (
                    Guid id,
                    string? note,
                    GuardService svc,
                    HttpContext ctx,
                    CancellationToken ct
                ) => (await svc.ResolveIncidentAsync(id, note, ct)).ToResult(ctx)
            )
            .WithName("guard.incidents.resolve");
    }

    /// <summary>The console is a live board, so its cache window is short (five seconds) and the booking, check-in and check-out
    /// activity that changes it drops the entries at once; the board event still refreshes open consoles.</summary>
    static IResult ConsoleAsync(Guid? lot)
    {
        var shared = new Shared<GuardService, ConsolePage?>(async (svc, ct) => await svc.ConsoleAsync(lot, ct));
        var board = StaffEvents.Board();
        var key = $"guard:{lot}";
        InertiaProp Part<T>(string prop, Func<ConsolePage?, T> pick) =>
            shared
                .Part(pick, $"{key}:{prop}", PageCache.LiveFreshFor, PageCache.LiveStaleFor, PageCache.AdminTag, PageCache.LotsTag)
                .Live(board);
        return Render(
            "guard/Console",
            new InertiaProps
            {
                ["lots"] = Part("lots", p => p?.Lots ?? []),
                ["lotId"] = Part("lotId", p => p?.LotId),
                ["lotTimeZoneId"] = Part("tz", p => p?.LotTimeZoneId),
                ["spots"] = Part("spots", p => p?.Spots ?? []),
                ["queue"] = Part("queue", p => p?.Queue ?? []),
                ["openSessions"] = Part("open", p => p?.OpenSessions ?? []),
                ["grace"] = new
                {
                    checkIn = GuardService.GraceMinutes,
                    overstay = GuardService.OverstayGraceMinutes,
                    noShow = GuardService.NoShowMinutes,
                },
            }
        );
    }

    static async Task<IResult> BoardAsync(GuardService svc, CancellationToken ct)
    {
        var page = await svc.BoardAsync(ct);
        var board = StaffEvents.Board();
        return Render(
            "guard/Console",
            new InertiaProps
            {
                ["boardOnly"] = true,
                ["lots"] = Live(page.Lots, board),
                ["openSessions"] = Live(page.OpenSessions, board),
                ["exitedSessions"] = Live(page.ExitedSessions, board),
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
            "guard/Incidents",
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
}
