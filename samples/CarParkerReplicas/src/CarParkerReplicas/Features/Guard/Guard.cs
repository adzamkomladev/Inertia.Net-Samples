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

    static async Task<IResult> ConsoleAsync(Guid? lot, GuardService svc, CancellationToken ct)
    {
        var page = await svc.ConsoleAsync(lot, ct);
        var board = StaffEvents.Board();
        if (page is null)
            return Render(
                "guard/Console",
                new InertiaProps
                {
                    ["lots"] = Live(Array.Empty<LotOption>(), board),
                    ["lotId"] = (Guid?)null,
                    ["spots"] = Live(Array.Empty<SpotView>(), board),
                    ["queue"] = Live(Array.Empty<QueueRow>(), board),
                    ["openSessions"] = Live(Array.Empty<SessionRow>(), board),
                }
            );

        return Render(
            "guard/Console",
            new InertiaProps
            {
                ["lots"] = Live(page.Lots, board),
                ["lotId"] = page.LotId,
                ["lotTimeZoneId"] = page.LotTimeZoneId,
                ["spots"] = Live(page.Spots, board),
                ["queue"] = Live(page.Queue, board),
                ["openSessions"] = Live(page.OpenSessions, board),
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
