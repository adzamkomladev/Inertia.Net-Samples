using Microsoft.EntityFrameworkCore;
using Runwick;
using TechLandier.Data;
using TechLandier.Features;

namespace TechLandier.Infrastructure;

[WorkflowName("order.lifecycle", Version = 1)]
public sealed record FollowOrder(Guid OrderId) : IWorkflow<string>;

// A transactional wake-up works even if a fast payment overtakes the checkout job.
// A signal never authorizes payment or fulfillment; each wake reads the committed order.
public sealed record OrderProgress(Guid OrderId, string Status) : IQueueJob;

public sealed class OrderProgressHandler(IWorkflowClient workflows) : IJobHandler<OrderProgress>
{
    public async Task HandleAsync(OrderProgress job, CancellationToken ct)
    {
        var start = await workflows.StartAsync(
            new FollowOrder(job.OrderId),
            new WorkflowStartOptions { BusinessId = $"order-{job.OrderId:N}" },
            ct
        );
        if (job.Status != OrderStatuses.Pending)
            await workflows.SignalAsync(
                start.RunId,
                "progress",
                job.Status,
                $"{job.OrderId:N}-{job.Status}",
                ct: ct
            );
    }
}

public sealed class OrderJourneyHandler(IJobOutbox jobs) : IWorkflowHandler<FollowOrder, string>
{
    public sealed record Progress(string Status, bool Paid, bool Shipped);

    public async Task<string> RunAsync(FollowOrder input, IWorkflowContext wf, CancellationToken ct)
    {
        var receipt = false;
        var shipping = false;
        var reminded = false;
        var remindNow = false;
        while (true)
        {
            var state = await wf.CommitAsync(
                jobs,
                "reconcile",
                async (db, token) =>
                {
                    var order = await db
                        .Orders.AsNoTracking()
                        .IgnoreQueryFilters()
                        .SingleOrDefaultAsync(o => o.Id == input.OrderId, token);
                    if (order is null || order.Status == OrderStatuses.Cancelled)
                        return new Progress(OrderStatuses.Cancelled, false, false);
                    var paid =
                        order.PaymentStatus == PaymentStatuses.Paid && order.ReceiptNumber != null;
                    if (paid && !receipt)
                        await jobs.StageAsync(db, new OrderPaidEmail(order.Id), token);
                    if (order.ShippedAt != null && !shipping)
                        await jobs.StageAsync(db, new OrderShippedEmail(order.Id), token);
                    if (
                        remindNow
                        && !receipt
                        && !paid
                        && order.PaymentMethod != PaymentMethods.PayOnDelivery
                        && order.CreatedAt <= DateTime.UtcNow.AddMinutes(-10)
                        && order.CreatedAt > DateTime.UtcNow.AddMinutes(-30)
                    )
                        await jobs.NotifyAsync(
                            db,
                            order.UserId,
                            AlertKinds.OrderStatus,
                            $"Payment pending for {order.Number}",
                            "Check payment status before trying again.",
                            $"/account/orders/{order.Number}",
                            token
                        );
                    return new Progress(order.Status, paid, order.ShippedAt != null);
                }
            );
            if (state.Status is OrderStatuses.Cancelled or OrderStatuses.Delivered)
                return state.Status;
            receipt |= state.Paid;
            shipping |= state.Shipped;
            var wait = await wf.ReadEventAsync<string>(
                "progress",
                !receipt && !reminded ? TimeSpan.FromMinutes(10) : TimeSpan.FromDays(30)
            );
            remindNow = wait.TimedOut && !receipt && !reminded;
            reminded |= remindNow;
        }
    }
}
