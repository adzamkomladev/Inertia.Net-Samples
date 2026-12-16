using CarParker.Data;
using CarParker.Features.Bookings;
using MongoDB.Driver;
using Runwick;

namespace CarParker.Infrastructure;

[WorkflowName("booking.journey", Version = 1)]
public sealed record BookingJourney(Guid ReservationId) : IWorkflow<int>;

public sealed class BookingJourneyHandler(AppDb db, JobEnqueuer jobs)
    : IWorkflowHandler<BookingJourney, int>
{
    public sealed record Window(Guid Id, DateTime Start);

    public async Task<int> RunAsync(BookingJourney input, IWorkflowContext wf, CancellationToken ct)
    {
        var id = input.ReservationId;
        var windows = await wf.StepAsync(
            "confirmed-windows",
            async step =>
            {
                var token = step.CancellationToken;
                if (
                    !await db
                        .Reservations.Find(r =>
                            r.Id == id && r.Status == ReservationStatus.Confirmed
                        )
                        .AnyAsync(token)
                )
                    return new List<Window>();
                await jobs.DispatchAsync(new BookingConfirmedEmail(id), token);
                return await db
                    .Occurrences.Find(o =>
                        o.ReservationId == id && o.Status == OccurrenceStatus.Scheduled
                    )
                    .SortBy(o => o.StartAtUtc)
                    .Project(o => new Window(o.Id, o.StartAtUtc))
                    .ToListAsync(token);
            }
        );
        var sent = 0;
        foreach (var window in windows)
        {
            await wf.SleepUntilAsync(
                "day-before",
                new DateTimeOffset(window.Start, TimeSpan.Zero).AddDays(-1)
            );
            var queued = await wf.StepAsync(
                "remind",
                async step =>
                {
                    var token = step.CancellationToken;
                    if (
                        window.Start <= DateTime.UtcNow
                        || !await db
                            .Occurrences.Find(o =>
                                o.Id == window.Id
                                && o.StartAtUtc == window.Start
                                && o.Status == OccurrenceStatus.Scheduled
                            )
                            .AnyAsync(token)
                    )
                        return false;
                    // The daily recovery sweep dispatches the same unique job for pre-upgrade bookings.
                    await jobs.DispatchAsync(new ReservationReminderEmail(id, window.Id), token);
                    return true;
                },
                key: window.Id.ToString("N")
            );
            if (queued)
                sent++;
        }
        return sent;
    }
}
