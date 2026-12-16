using CarParker.Data;
using CarParker.Features.Alerts;
using CarParker.Features.Bookings;
using MongoDB.Driver;
using Runwick;

namespace CarParker.Infrastructure;

[WorkflowName("driver.welcome", Version = 1)]
public sealed record DriverWelcome(Guid UserId) : IWorkflow<int>;

public sealed class DriverWelcomeHandler(AppDb db, AlertsService alerts)
    : IWorkflowHandler<DriverWelcome, int>
{
    public async Task<int> RunAsync(DriverWelcome input, IWorkflowContext wf, CancellationToken ct)
    {
        var uid = input.UserId;
        for (var day = 1; day <= 3; day += 2)
        {
            await wf.SleepAsync("settle-in", TimeSpan.FromDays(day == 1 ? 1 : 2));
            var sent = await wf.StepAsync(
                "parking-tip",
                async step =>
                {
                    var token = step.CancellationToken;
                    if (
                        !await db
                            .Users.Find(u =>
                                u.Id == uid
                                && u.EmailVerifiedAt != null
                                && u.Role == UserRole.Customer
                            )
                            .AnyAsync(token)
                    )
                        return false;
                    var booked = await db
                        .Reservations.Find(r =>
                            r.UserId == uid && r.Status == ReservationStatus.Confirmed
                        )
                        .AnyAsync(token);
                    if (day == 3 && booked)
                        return false;
                    await alerts.CreateAsync(
                        uid,
                        "welcome",
                        booked ? "Ready for arrival?" : "Planning a parking spot?",
                        booked
                                ? "Open your booking to check your bay and arrival window before you set off."
                            : day == 1
                                ? "Compare prices and availability by lot. Times follow the lot’s local clock."
                            : "For a regular commute, choose a recurring window instead of booking every day.",
                        booked ? "/account/bookings" : "/lots",
                        ct: token,
                        sourceKey: $"welcome:{uid:N}:{day}"
                    );
                    return true;
                }
            );
            if (!sent)
                return day == 1 ? 0 : 1;
        }
        return 2;
    }
}
