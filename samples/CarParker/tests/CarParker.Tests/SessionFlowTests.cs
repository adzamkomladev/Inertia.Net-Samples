using System.Net;
using CarParker.Data;
using CarParker.Features.Bookings;
using CarParker.Features.Guard;
using CarParker.Features.Lots;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

namespace CarParker.Tests;

public sealed class SessionFlowTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Check_in_needs_a_window_inside_the_grace_and_settles_pay_at_gate()
    {
        var (customer, _) = await app.SharedUserAsync();
        var (guard, guardId) = await app.SharedUserAsync(UserRole.Guard);
        var (client, _) = await app.SharedUserAsync();
        var (lot, spots) = await app.SeedLotAsync("Grace deck", spotCount: 2);
        var lateStart = DateTime.UtcNow.AddHours(2);

        // Far outside the ±15 min grace: refused, nothing changes.
        using var far = await app.BookAsync(
            customer,
            lot,
            spots[0],
            lateStart,
            lateStart.AddHours(2)
        );
        using var refused = await app.SendAsync(
            guard,
            "/guard/check-in",
            new
            {
                lotId = lot.Id,
                spotId = spots[0].Id,
                plateNo = "cp-01",
            }
        );
        Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        Assert.Equal(
            0,
            await app.QueryAsync(async db =>
                await db.ParkingSessions.CountDocumentsAsync(s => s.SpotId == spots[0].Id)
            )
        );
        Assert.Equal(
            SpotState.Booked,
            await app.QueryAsync(async db =>
                await db.Spots.Find(s => s.Id == spots[0].Id).Project(s => s.State).SingleAsync()
            )
        );

        // Within grace on a pay-at-gate booking: the session starts and the gate payment settles.
        using var near = await app.BookAsync(
            customer,
            lot,
            spots[1],
            DateTime.UtcNow.AddMinutes(5),
            DateTime.UtcNow.AddMinutes(65),
            method: "pay_at_gate"
        );
        var reservationId = await AppFactory.BookingIdOfAsync(near);
        using var checkedIn = await app.SendAsync(
            guard,
            "/guard/check-in",
            new
            {
                lotId = lot.Id,
                spotId = spots[1].Id,
                plateNo = "cp-01",
            }
        );
        Assert.Equal(HttpStatusCode.Redirect, checkedIn.StatusCode);

        var session = await app.QueryAsync(async db =>
            await db.ParkingSessions.Find(s => s.SpotId == spots[1].Id).SingleAsync()
        );
        Assert.Equal(SessionStatus.InProgress, session.Status);
        Assert.Equal("CP-01", session.PlateNo);
        Assert.Equal(guardId, session.EnteredById);
        Assert.Equal(
            SpotState.Occupied,
            await app.QueryAsync(async db =>
                await db.Spots.Find(s => s.Id == spots[1].Id).Project(s => s.State).SingleAsync()
            )
        );
        var occurrence = await app.QueryAsync(async db =>
            await db.Occurrences.Find(o => o.ReservationId == reservationId).SingleAsync()
        );
        Assert.Equal(OccurrenceStatus.Active, occurrence.Status);
        Assert.Equal(occurrence.Id, session.OccurrenceId);
        var payment = await app.QueryAsync(async db =>
            await db.Payments.Find(p => p.ReservationId == reservationId).SingleAsync()
        );
        Assert.Equal(PaymentStatus.Paid, payment.Status);
        Assert.StartsWith("gate-", payment.TxRef);
    }

    [Fact]
    public async Task Check_out_ends_the_session_completes_the_reservation_and_notifies_the_driver()
    {
        var (customer, customerId) = await app.SharedUserAsync();
        var (guard, guardId) = await app.SharedUserAsync(UserRole.Guard);
        var (lot, spots) = await app.SeedLotAsync("Checkout deck", spotCount: 1);
        using var booking = await app.BookAsync(
            customer,
            lot,
            spots[0],
            DateTime.UtcNow.AddMinutes(5),
            DateTime.UtcNow.AddMinutes(65)
        );
        var reservationId = await AppFactory.BookingIdOfAsync(booking);
        using (
            await app.SendAsync(
                guard,
                "/guard/check-in",
                new { lotId = lot.Id, spotId = spots[0].Id }
            )
        ) { }

        using var checkedOut = await app.SendAsync(
            guard,
            "/guard/check-out",
            new { lotId = lot.Id, spotId = spots[0].Id }
        );
        Assert.Equal(HttpStatusCode.Redirect, checkedOut.StatusCode);

        var session = await app.QueryAsync(async db =>
            await db.ParkingSessions.Find(s => s.SpotId == spots[0].Id).SingleAsync()
        );
        Assert.Equal(SessionStatus.Exited, session.Status);
        Assert.NotNull(session.ExitedAtUtc);
        Assert.Equal(guardId, session.ExitedById);
        Assert.Null(session.CancelReason); // a plain checkout is not a forced close
        Assert.Equal(
            SpotState.Free,
            await app.QueryAsync(async db =>
                await db.Spots.Find(s => s.Id == spots[0].Id).Project(s => s.State).SingleAsync()
            )
        );
        Assert.Equal(
            OccurrenceStatus.Done,
            await app.QueryAsync(async db =>
                await db
                    .Occurrences.Find(o => o.ReservationId == reservationId)
                    .Project(o => o.Status)
                    .SingleAsync()
            )
        );
        var reservation = await app.ReservationAsync(reservationId);
        Assert.Equal(ReservationStatus.Completed, reservation!.Status);
        Assert.NotNull(reservation.CompletedAt);
        // The fixture user is shared by every test in this class, so session alerts accumulate.
        Assert.True(
            await app.QueryAsync(async db =>
                await db.Alerts.CountDocumentsAsync(a =>
                    a.UserId == customerId && a.Kind == "session"
                )
            ) >= 1
        );

        // The checkout email job is processed by Runwick (empty Maileroo key logs instead of sending); its payload carries ids only.
        Assert.Equal(
            "succeeded",
            await app.WaitForJobAsync("mail.session-ended", session.Id.ToString())
        );
    }

    [Fact]
    public async Task A_new_booking_mails_its_confirmation_once()
    {
        var (customer, _) = await app.SharedUserAsync();
        var (lot, spots) = await app.SeedLotAsync("Confirm deck", spotCount: 1);
        using var booking = await app.BookAsync(
            customer,
            lot,
            spots[0],
            DateTime.UtcNow.AddHours(3),
            DateTime.UtcNow.AddHours(5)
        );
        var reservationId = await AppFactory.BookingIdOfAsync(booking);

        // Queued after the booking commits; the payload is the reservation id only.
        Assert.Equal(
            "succeeded",
            await app.WaitForJobAsync("mail.booking-confirmed", reservationId.ToString())
        );
    }

    [Fact]
    public async Task Guards_resolve_overstays_with_a_note_and_alert_the_driver()
    {
        var (customer, customerId) = await app.SharedUserAsync();
        var (guard, _) = await app.SharedUserAsync(UserRole.Guard);
        var (lot, spots) = await app.SeedLotAsync("Overstay deck", spotCount: 1);
        using var booking = await app.BookAsync(
            customer,
            lot,
            spots[0],
            DateTime.UtcNow.AddMinutes(5),
            DateTime.UtcNow.AddMinutes(65)
        );
        using (
            await app.SendAsync(
                guard,
                "/guard/check-in",
                new { lotId = lot.Id, spotId = spots[0].Id }
            )
        ) { }
        var sessionId = await app.QueryAsync(async db =>
            await db
                .ParkingSessions.Find(s => s.SpotId == spots[0].Id)
                .Project(s => s.Id)
                .SingleAsync()
        );

        using var resolved = await app.SendAsync(
            guard,
            $"/guard/sessions/{sessionId}/resolve?note=valet",
            new { }
        );
        Assert.Equal(HttpStatusCode.Redirect, resolved.StatusCode);

        var session = await app.QueryAsync(async db =>
            await db.ParkingSessions.Find(s => s.Id == sessionId).SingleAsync()
        );
        Assert.Equal(SessionStatus.Exited, session.Status);
        Assert.Equal("overstay: valet", session.CancelReason);
        Assert.Equal(
            SpotState.Free,
            await app.QueryAsync(async db =>
                await db.Spots.Find(s => s.Id == spots[0].Id).Project(s => s.State).SingleAsync()
            )
        );
        Assert.Equal(
            1,
            await app.QueryAsync(async db =>
                await db.Alerts.CountDocumentsAsync(a =>
                    a.UserId == customerId && a.Kind == "overstay" && a.Title == "Overstay resolved"
                )
            )
        );
    }

    [Fact]
    public async Task Admins_can_force_close_an_open_session()
    {
        var (customer, _) = await app.SharedUserAsync();
        var (guard, _) = await app.SharedUserAsync(UserRole.Guard);
        var (admin, adminId) = await app.SharedUserAsync(UserRole.Admin);
        var (lot, spots) = await app.SeedLotAsync("Force close deck", spotCount: 1);
        using var booking = await app.BookAsync(
            customer,
            lot,
            spots[0],
            DateTime.UtcNow.AddMinutes(5),
            DateTime.UtcNow.AddMinutes(65)
        );
        using (
            await app.SendAsync(
                guard,
                "/guard/check-in",
                new { lotId = lot.Id, spotId = spots[0].Id }
            )
        ) { }
        var sessionId = await app.QueryAsync(async db =>
            await db
                .ParkingSessions.Find(s => s.SpotId == spots[0].Id)
                .Project(s => s.Id)
                .SingleAsync()
        );

        using var closed = await app.SendAsync(
            admin,
            $"/admin/sessions/{sessionId}/force-close?note=inspection",
            new { }
        );
        Assert.Equal(HttpStatusCode.Redirect, closed.StatusCode);

        var session = await app.QueryAsync(async db =>
            await db.ParkingSessions.Find(s => s.Id == sessionId).SingleAsync()
        );
        Assert.Equal(SessionStatus.Exited, session.Status);
        Assert.Equal("force_close: inspection", session.CancelReason);
        Assert.Equal(adminId, session.ExitedById);
        Assert.Equal(
            SpotState.Free,
            await app.QueryAsync(async db =>
                await db.Spots.Find(s => s.Id == spots[0].Id).Project(s => s.State).SingleAsync()
            )
        );
    }
}
