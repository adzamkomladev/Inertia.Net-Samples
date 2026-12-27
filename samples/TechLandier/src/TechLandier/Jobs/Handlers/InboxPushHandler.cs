using Inertia.Net.Pwa;
using Microsoft.EntityFrameworkCore;
using Runwick;
using TechLandier.Data;
using TechLandier.Features;

namespace TechLandier.Infrastructure;

public static class InboxDelivery
{
    // Reuse the business transaction, including Runwick workflow checkpoints.
    public static async Task SaveInboxAsync(this AppDb db, IJobOutbox jobs, CancellationToken ct)
    {
        var notices = db
            .ChangeTracker.Entries<Alert>()
            .Where(e =>
                e.State == EntityState.Added
                && e.Entity.ReadAt == null
                && InboxPush.IsServiceUpdate(e.Entity.Kind)
            )
            .Select(e => e.Entity)
            .ToList();
        if (notices.Count == 0)
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        await using var tx =
            db.Database.CurrentTransaction == null
                ? await db.Database.BeginTransactionAsync(ct)
                : null;
        await db.SaveChangesAsync(ct);
        var users = notices.Select(n => n.UserId).Distinct().ToArray();
        var devices = await db
            .PushInstallations.Where(d =>
                d.Enabled && d.ExpiresUtc > DateTime.UtcNow && users.Contains(d.UserId)
            )
            .Select(d => new { d.UserId, d.Registration })
            .ToListAsync(ct);
        var pending = notices
            .Join(
                devices,
                n => n.UserId,
                d => d.UserId,
                (n, d) => (IQueueJob)new InboxPush(n.Id, d.Registration)
            )
            .ToList();
        foreach (var batch in pending.Chunk(100))
            await jobs.StageManyAsync(db, batch, ct);
        if (tx != null)
            await tx.CommitAsync(ct);
    }
}

public sealed class InboxPushHandler(
    AppDb db,
    IPushSubscriptionStore store,
    ILogger<InboxPushHandler> log,
    IInboxPushSender? sender = null
) : IJobHandler<InboxPush>
{
    public async Task HandleAsync(InboxPush job, CancellationToken ct)
    {
        if (sender == null)
            return;
        var device = await db
            .PushInstallations.AsNoTracking()
            .SingleOrDefaultAsync(
                x =>
                    x.Registration == job.Registration
                    && x.Enabled
                    && x.ExpiresUtc > DateTime.UtcNow
                    && db.Users.Any(u => u.Id == x.UserId && u.EmailVerifiedAt != null),
                ct
            );
        if (device == null)
            return;
        var inbox = db.Alerts.Where(n => n.UserId == device.UserId && n.ReadAt == null);
        var notice = await inbox
            .Where(n => n.Id == job.EventId)
            .Select(n => new
            {
                n.CreatedAt,
                n.Kind,
                Unread = inbox.Count(),
            })
            .SingleOrDefaultAsync(ct);
        if (notice == null || !InboxPush.IsServiceUpdate(notice.Kind))
            return;
        var expires = new DateTimeOffset(notice.CreatedAt.AddHours(1), TimeSpan.Zero);
        if (expires <= DateTimeOffset.UtcNow || device.RetryAfterUtc >= expires.UtcDateTime)
            return;
        if (device.RetryAfterUtc > DateTime.UtcNow)
            throw new InvalidOperationException("Push provider requested backoff.");

        var binding = await store.FindAsync(device.Partition, device.Id, ct);
        if (binding?.Registration != job.Registration || !binding.Device.Enabled)
            return;
        var result = await sender.SendAsync(binding, job.EventId, notice.Unread, expires, ct);
        if (result.Transient)
        {
            if (result.RetryAfter is { } delay && delay > TimeSpan.Zero)
            {
                var until = DateTime.UtcNow.Add(
                    delay > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : delay
                );
                await db
                    .PushInstallations.Where(d =>
                        d.Registration == job.Registration
                        && (d.RetryAfterUtc == null || d.RetryAfterUtc < until)
                    )
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.RetryAfterUtc, until), ct);
            }
            throw new InvalidOperationException($"Push provider returned {result.Status}.");
        }
        if (result.Status >= 400 && result.Status is not (404 or 410))
            log.LogWarning("Inbox push rejected with status {Status}", result.Status);
    }
}
