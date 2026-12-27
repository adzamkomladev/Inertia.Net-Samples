using Runwick;

namespace TechLandier.Features;

public sealed class PushInstallation
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string Partition { get; set; }
    public Guid Registration { get; set; }
    public required string EndpointDigest { get; set; }
    public required string ProtectedDevice { get; set; }
    public bool Enabled { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? RetryAfterUtc { get; set; }
}

public sealed record InboxPush(Guid EventId, Guid Registration) : IQueueJob
{
    // New categories stay inbox-only until explicitly included.
    public static bool IsServiceUpdate(string kind) =>
        kind
            is AlertKinds.OrderStatus
                or AlertKinds.InstallmentDue
                or AlertKinds.Overdue
                or AlertKinds.Insurance
                or AlertKinds.Warranty
                or AlertKinds.Repair
                or AlertKinds.Reply;
}
