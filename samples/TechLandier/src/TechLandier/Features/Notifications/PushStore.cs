using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inertia.Net.Pwa;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TechLandier.Data;
using TechLandier.Infrastructure;
using TechLandier.Infrastructure.Setup;

namespace TechLandier.Features;

public sealed class PushStore(
    AppDb db,
    IDataProtectionProvider protection,
    IHttpContextAccessor accessor
) : IPushSubscriptionStore
{
    readonly IDataProtector protector = protection.CreateProtector("TechLandier.WebPush.v1");

    PushDevice Read(PushInstallation row) =>
        JsonSerializer.Deserialize<PushDevice>(protector.Unprotect(row.ProtectedDevice))!;

    public async Task<Guid?> BindAsync(
        string partition,
        Guid installation,
        PushDevice device,
        CancellationToken ct
    )
    {
        var http = accessor.HttpContext;
        if (
            http == null
            || PwaSetup.Partition(http) != partition
            || http.User.UserIdOrNull() is not { } uid
            || PwaSetup.Ticket(http)?.ExpiresUtc is not { } expiry
        )
            return null;
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(device.Endpoint)));
        var now = DateTime.UtcNow;
        try
        {
            // Serialize the per-account quota with the uniqueness checks, even on separate workers.
            await using var tx = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                ct
            );
            await db
                .PushInstallations.Where(x =>
                    x.ExpiresUtc <= now
                    && (x.UserId == uid || x.Id == installation || x.EndpointDigest == digest)
                )
                .ExecuteDeleteAsync(ct);
            var row = await db.PushInstallations.SingleOrDefaultAsync(
                x => x.Id == installation,
                ct
            );
            if (row != null && (row.Partition != partition || row.UserId != uid))
                return null;
            if (
                row == null
                && await db.PushInstallations.CountAsync(x => x.UserId == uid, ct) >= 10
            )
                return null;
            if (
                await db.PushInstallations.AnyAsync(
                    x => x.Id != installation && x.EndpointDigest == digest,
                    ct
                )
            )
                return null;

            if (row == null)
            {
                row = new PushInstallation
                {
                    Id = installation,
                    UserId = uid,
                    Partition = partition,
                    EndpointDigest = digest,
                    ProtectedDevice = protector.Protect(JsonSerializer.Serialize(device)),
                    Enabled = device.Enabled,
                    Registration = Guid.NewGuid(),
                };
                db.PushInstallations.Add(row);
            }
            else if (Read(row) != device)
            {
                row.EndpointDigest = digest;
                row.ProtectedDevice = protector.Protect(JsonSerializer.Serialize(device));
                row.Enabled = device.Enabled;
                row.Registration = Guid.NewGuid();
            }
            row.ExpiresUtc = expiry.UtcDateTime;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return row.Registration;
        }
        catch (DbUpdateConcurrencyException)
        {
            return null;
        }
        catch (DbUpdateException e)
            when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" or "40001" })
        {
            return null;
        }
        catch (Npgsql.PostgresException e) when (e.SqlState == "40001")
        {
            return null;
        }
    }

    public async Task<PushBinding?> FindAsync(
        string partition,
        Guid installation,
        CancellationToken ct
    )
    {
        var row = await db
            .PushInstallations.AsNoTracking()
            .SingleOrDefaultAsync(
                x =>
                    x.Id == installation
                    && x.Partition == partition
                    && x.ExpiresUtc > DateTime.UtcNow,
                ct
            );
        return row == null ? null : new PushBinding(partition, row.Id, row.Registration, Read(row));
    }

    public async Task RevokeAsync(
        string partition,
        Guid? installation,
        Guid? registration,
        CancellationToken ct
    )
    {
        var rows = db.PushInstallations.Where(x => x.Partition == partition);
        if (installation != null || registration != null)
            rows = rows.Where(x => x.Id == installation && x.Registration == registration);
        await rows.ExecuteDeleteAsync(ct);
    }
}
