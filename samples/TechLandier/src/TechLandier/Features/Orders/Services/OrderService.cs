using System.Security.Cryptography;
using Inertia.Net;
using Microsoft.EntityFrameworkCore;
using TechLandier.Data;
using TechLandier.Infrastructure;
using static TechLandier.Features.OrderUtils;

namespace TechLandier.Features;

/// What a committed transition still owes the outside world: caches and realtime pushes.
public sealed record OrderMove(
    Order Order,
    string Title,
    string Body,
    string Href,
    bool AlertAdded
);

/// Order reads for customers (guest tracking, account) and admins, the status machine, and human numbering.
/// The detail loaders run as parallel Inertia props, so they use their own contexts.
public sealed class OrderService(
    AppDb db,
    IDbContextFactory<AppDb> dbs,
    IJobOutbox jobs,
    RealtimeEvents realtime,
    IInertiaCache cache
)
{
    const int AccountPageSize = 50;
    const int AdminPageSize = 25;

    static readonly Dictionary<string, string[]> Transitions = new()
    {
        [OrderStatuses.Pending] = [OrderStatuses.Paid, OrderStatuses.Cancelled],
        [OrderStatuses.Paid] = [OrderStatuses.Processing, OrderStatuses.Cancelled],
        [OrderStatuses.Processing] = [OrderStatuses.Shipped, OrderStatuses.Cancelled],
        [OrderStatuses.Shipped] = [OrderStatuses.Delivered],
    };

    static readonly string[] AdminFilters =
    [
        OrderStatuses.Pending,
        OrderStatuses.Paid,
        OrderStatuses.Processing,
        OrderStatuses.Shipped,
        OrderStatuses.Delivered,
        OrderStatuses.Cancelled,
    ];

    public static bool CanMove(string from, string to) =>
        Transitions.GetValueOrDefault(from)?.Contains(to) == true;

    // ----------------------------------------------------------- order detail

    static IQueryable<OrderDetail> Details(AppDb db, IQueryable<Order> orders) =>
        orders.Select(o => new OrderDetail(
            o.Id,
            o.Number,
            o.Status,
            o.PaymentStatus,
            o.PaymentMethod,
            o.Subtotal,
            o.DiscountTotal,
            o.ShippingFee,
            o.Total,
            o.PaidAt,
            o.ShippedAt,
            o.DeliveredAt,
            o.CancelledAt,
            o.CancelReason,
            o.ReceiptNumber,
            o.CreatedAt,
            o.Items.Select(i => new OrderItemRow(
                    i.Id,
                    i.ProductId,
                    i.Name,
                    i.Sku,
                    i.ImageArt,
                    i.UnitPrice,
                    i.Qty,
                    i.LineTotal,
                    i.Product != null ? i.Product.Slug : null
                ))
                .ToList(),
            db.PayPlans.Where(p => p.OrderId == o.Id)
                .Select(p => new PlanBrief(
                    p.InstallmentCount,
                    db.Installments.Count(i =>
                        i.PlanId == p.Id && i.Status == InstallmentStatuses.Paid
                    )
                ))
                .FirstOrDefault()
        ));

    /// Guests follow /orders/{number}?t={token}; owners open it signed in. Guests with a wrong token learn nothing.
    public async Task<(OrderDetail? Order, bool Forbidden, bool IsOwner)> TrackedOrderAsync(
        string number,
        string? token,
        Guid? uid,
        CancellationToken ct
    )
    {
        var found = await db
            .Orders.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(o => o.Number == number)
            .Select(o => new { o.UserId, o.AccessToken })
            .FirstOrDefaultAsync(ct);
        if (found is null || (found.UserId != uid && found.AccessToken != token))
            return (null, found is not null && uid is not null, false);
        return (
            await Details(
                    db,
                    db.Orders.AsNoTracking().IgnoreQueryFilters().Where(o => o.Number == number)
                )
                .FirstAsync(ct),
            false,
            found.UserId == uid
        );
    }

    public async Task<OrderDetail?> AccountOrderAsync(
        string number,
        Guid uid,
        CancellationToken ct
    ) =>
        await Details(
                db,
                db.Orders.AsNoTracking()
                    .IgnoreQueryFilters()
                    .Where(o => o.Number == number && o.UserId == uid)
            )
            .FirstOrDefaultAsync(ct);

    public async Task<Guid?> AdminOrderIdAsync(string number, CancellationToken ct) =>
        await db
            .Orders.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(o => o.Number == number)
            .Select(o => (Guid?)o.Id)
            .FirstOrDefaultAsync(ct);

    public async Task<OrderDetail?> AdminOrderAsync(string number, CancellationToken ct) =>
        await Details(
                db,
                db.Orders.AsNoTracking().IgnoreQueryFilters().Where(o => o.Number == number)
            )
            .FirstOrDefaultAsync(ct);

    public async Task<List<OrderEventRow>> EventsAsync(Guid orderId, CancellationToken ct)
    {
        await using var own = await dbs.CreateDbContextAsync(ct);
        return await own
            .OrderEvents.AsNoTracking()
            .Where(e => e.OrderId == orderId)
            .OrderBy(e => e.At)
            .ThenBy(e => e.Id)
            .Select(e => new OrderEventRow(e.Id, e.Status, e.Note, e.At))
            .ToListAsync(ct);
    }

    public async Task<DeliveryView?> DeliveryAsync(Guid orderId, CancellationToken ct)
    {
        await using var own = await dbs.CreateDbContextAsync(ct);
        return await own
            .Deliveries.AsNoTracking()
            .Where(d => d.OrderId == orderId)
            .Select(d => new DeliveryView(
                d.Status,
                d.FeeCollected,
                d.CashCollected,
                d.FailedReason,
                d.AssignedAt,
                d.PickedUpAt,
                d.DeliveredAt,
                d.Rider != null ? d.Rider.Name : null,
                d.Rider != null ? d.Rider.Phone : null,
                d.Rider != null ? d.Rider.Vehicle : null,
                d.Rider != null ? d.Rider.Service : null,
                d.Zone != null ? d.Zone.Name : null,
                d.ZoneId,
                d.Zone != null ? d.Zone.EtaText : null,
                d.Id
            ))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<PlanView?> PlanAsync(Guid orderId, CancellationToken ct)
    {
        await using var own = await dbs.CreateDbContextAsync(ct);
        return await CreditService
            .PlanViews(own, own.PayPlans.Where(p => p.OrderId == orderId))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<List<WarrantyView>> WarrantiesAsync(Guid orderId, CancellationToken ct)
    {
        await using var own = await dbs.CreateDbContextAsync(ct);
        return await own
            .Warranties.AsNoTracking()
            .Where(w => w.OrderItem.OrderId == orderId)
            .Select(w => new WarrantyView(
                w.Id,
                w.OrderItem.Name,
                w.SerialNumber,
                w.StartOn,
                w.EndOn,
                w.Status
            ))
            .ToListAsync(ct);
    }

    public async Task<List<InsuranceView>> InsurancesAsync(Guid orderId, CancellationToken ct)
    {
        await using var own = await dbs.CreateDbContextAsync(ct);
        return await own
            .DeviceInsurances.AsNoTracking()
            .Where(d => d.OrderId == orderId)
            .Select(d => new InsuranceView(
                d.Id,
                d.ProductId,
                d.DeviceName,
                d.DeviceSerial,
                d.Premium,
                d.CoverageAmount,
                d.StartOn,
                d.EndOn,
                d.Status
            ))
            .ToListAsync(ct);
    }

    /// Items of the order the customer can still review (active product, no review yet).
    public async Task<List<ReviewCta>> ReviewCtasAsync(Guid orderId, Guid uid, CancellationToken ct)
    {
        await using var own = await dbs.CreateDbContextAsync(ct);
        return await own
            .OrderItems.AsNoTracking()
            .Where(i =>
                i.OrderId == orderId
                && i.Product != null
                && !own.Reviews.Any(r => r.ProductId == i.ProductId && r.UserId == uid)
            )
            .Select(i => new ReviewCta(i.Product!.Slug, i.Name, i.Order.DeliveredAt != null))
            .ToListAsync(ct);
    }

    public async Task<List<PaymentRow>> PaymentsAsync(Guid orderId, CancellationToken ct)
    {
        await using var own = await dbs.CreateDbContextAsync(ct);
        return await own
            .Payments.AsNoTracking()
            .Where(p => p.OrderId == orderId)
            .Select(p => new PaymentRow(
                p.Id,
                p.Method,
                p.ProviderTxRef,
                p.Amount,
                p.Status,
                p.PaidAt
            ))
            .ToListAsync(ct);
    }

    public async Task<OrderCustomer> CustomerAsync(Guid orderId, CancellationToken ct)
    {
        await using var own = await dbs.CreateDbContextAsync(ct);
        return await own
            .Orders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new OrderCustomer(
                o.AddressSnapshot.RecipientName,
                o.AddressSnapshot.Phone,
                o.AddressSnapshot.StreetLabel,
                o.Notes,
                o.User.Email,
                o.User.Name
            ))
            .FirstAsync(ct);
    }

    public async Task<List<RiderRow>> ActiveRidersAsync(CancellationToken ct)
    {
        await using var own = await dbs.CreateDbContextAsync(ct);
        return await own
            .Riders.AsNoTracking()
            .Where(r => r.IsActive)
            .OrderBy(r => r.Name)
            .Select(r => new RiderRow(r.Id, r.Name, r.Phone, r.Vehicle, r.Service))
            .ToListAsync(ct);
    }

    // --------------------------------------------------------------- lists

    public async Task<List<AccountOrderRow>> AccountOrdersAsync(Guid uid, CancellationToken ct) =>
        await db
            .Orders.AsNoTracking()
            .Where(o => o.UserId == uid)
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .Take(AccountPageSize)
            .Select(o => new AccountOrderRow(
                o.Id,
                o.Number,
                o.Status,
                o.PaymentStatus,
                o.PaymentMethod,
                o.Total,
                o.CreatedAt,
                o.Items.Select(i => i.Name).ToList(),
                db.Reviews.Any(r =>
                    r.UserId == uid && o.Items.Any(i => i.ProductId == r.ProductId)
                ),
                db.PayPlans.Where(p => p.OrderId == o.Id)
                    .Select(p => new PlanBrief(
                        p.InstallmentCount,
                        db.Installments.Count(i =>
                            i.PlanId == p.Id && i.Status == InstallmentStatuses.Paid
                        )
                    ))
                    .FirstOrDefault()
            ))
            .ToListAsync(ct);

    public async Task<Page<AdminOrderRow>> AdminOrdersAsync(
        string? status,
        string? q,
        PageRequest page,
        CancellationToken ct
    )
    {
        var query = db.Orders.AsNoTracking();
        if (status is not null && AdminFilters.Contains(status))
            query = query.Where(o => o.Status == status);
        if (q?.Trim() is { Length: > 0 } term)
        {
            var like = $"%{term}%";
            query = query.Where(o =>
                EF.Functions.ILike(o.Number, like)
                || EF.Functions.ILike(o.AddressSnapshot.RecipientName, like)
                || EF.Functions.ILike(o.User.Name, like)
                || EF.Functions.ILike(o.User.Email, like)
            );
        }
        // No total count: the console reloads these rows after every admin pulse, and finished pages just
        // page forward from the hasMore marker.
        return await query
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .Select(o => new AdminOrderRow(
                o.Id,
                o.Number,
                o.Status,
                o.PaymentStatus,
                o.PaymentMethod,
                o.Total,
                o.CreatedAt,
                o.User.Name,
                o.User.Email,
                o.AddressSnapshot.RecipientName,
                db.Deliveries.Where(d => d.OrderId == o.Id)
                    .Select(d => new DeliveryBrief(d.Status, d.Rider != null ? d.Rider.Name : null))
                    .FirstOrDefault(),
                db.PayPlans.Where(p => p.OrderId == o.Id)
                    .Select(p => new PlanBrief(
                        p.InstallmentCount,
                        db.Installments.Count(i =>
                            i.PlanId == p.Id && i.Status == InstallmentStatuses.Paid
                        )
                    ))
                    .FirstOrDefault()
            ))
            .ToPageAsync(page with { PerPage = AdminPageSize }, countTotal: false, ct: ct);
    }

    // ------------------------------------------------- state machine engine

    /// Applies a status change to a tracked order and commits it, then runs the after-commit side effects.
    /// Staged jobs, the timeline event, the alert and any stock release share one transaction.
    /// Returns false when the workflow does not allow the move.
    public async Task<bool> TransitionAsync(
        Order order,
        string to,
        string? note,
        Guid? byUserId,
        CancellationToken ct,
        string? cancelEmailReason = null
    )
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (
            await ApplyAsync(order, to, note, byUserId, cancelEmailReason, releaseStock: true, ct)
            is not { } move
        )
            return false;
        await db.SaveInboxAsync(jobs, ct);
        await tx.CommitAsync(ct);
        await AfterCommitAsync([move], invalidateTags: true, ct);
        return true;
    }

    /// The status change itself, inside the caller's open transaction: timeline event, payment state, delivery row,
    /// stock release on cancel, alert, and the email jobs staged with it. The caller saves and commits, then calls
    /// <see cref="AfterCommitAsync"/>. A cancel carrying <paramref name="cancelEmailReason"/> also mails the customer.
    /// Batch callers pass <paramref name="userIsAdmin"/> from one preloaded query instead of one lookup per order.
    /// Returns null when the workflow does not allow the move.
    public async Task<OrderMove?> ApplyAsync(
        Order order,
        string to,
        string? note,
        Guid? byUserId,
        string? cancelEmailReason,
        bool releaseStock,
        CancellationToken ct,
        bool? userIsAdmin = null
    )
    {
        if (!CanMove(order.Status, to))
            return null;
        var at = DateTime.UtcNow;
        await jobs.StageAsync(db, new OrderProgress(order.Id, to), ct);
        order.Status = to;
        order.UpdatedAt = at;

        switch (to)
        {
            case OrderStatuses.Paid:
                order.PaidAt = at;
                order.PaymentStatus = PaymentStatuses.Paid;
                order.ReceiptNumber ??= NewReceiptNumber(at);
                break;
            case OrderStatuses.Shipped:
                order.ShippedAt = at;
                if (!await db.Deliveries.AnyAsync(d => d.OrderId == order.Id, ct))
                    db.Deliveries.Add(new Delivery { OrderId = order.Id, ZoneId = order.ZoneId });
                break;
            case OrderStatuses.Delivered:
                order.DeliveredAt = at;
                break;
            case OrderStatuses.Cancelled:
                await db.Database.ExecuteSqlAsync(
                    $"SELECT pg_advisory_xact_lock(hashtext({order.UserId.ToString()}))",
                    ct
                );
                var plan = await db.PayPlans.SingleOrDefaultAsync(p => p.OrderId == order.Id, ct);
                if (plan is { Status: PayPlanStatuses.Active or PayPlanStatuses.Defaulted })
                {
                    plan.Status = PayPlanStatuses.Cancelled;
                    await db
                        .Installments.Where(i =>
                            i.PlanId == plan.Id
                            && (
                                i.Status == InstallmentStatuses.Due
                                || i.Status == InstallmentStatuses.Overdue
                            )
                        )
                        .ExecuteUpdateAsync(
                            s => s.SetProperty(i => i.Status, InstallmentStatuses.Waived),
                            ct
                        );
                    await jobs.StageAsync(db, new PlanProgress(plan.Id, Guid.Empty), ct);
                }
                order.CancelledAt = at;
                order.CancelReason = note ?? order.CancelReason;
                if (order.PaymentStatus == PaymentStatuses.Paid)
                {
                    order.PaymentStatus = PaymentStatuses.Refunded; // dev policy: a cancelled paid order refunds itself
                    await jobs.StageAsync(db, new OrderRefundEmail(order.Id), ct);
                }
                else if (cancelEmailReason is not null)
                    await jobs.StageAsync(
                        db,
                        new OrderCancelledEmail(order.Id, cancelEmailReason),
                        ct
                    );
                if (releaseStock)
                    await ReleaseStockAsync([order], at, ct);
                break;
        }

        db.OrderEvents.Add(
            new OrderEvent
            {
                OrderId = order.Id,
                Status = to,
                Note = note,
                ByUserId = byUserId,
                At = at,
            }
        );
        var title = $"Order {order.Number} is {to}";
        var body = to switch
        {
            OrderStatuses.Paid => "Payment confirmed. We are preparing your order.",
            OrderStatuses.Processing => "Your order is being packed.",
            OrderStatuses.Shipped => $"Shipped. {note}",
            OrderStatuses.Delivered => "Delivered. Enjoy your new tech!",
            _ => $"Order cancelled. {note ?? "Payment refunded where applicable."}",
        };
        var href = $"/account/orders/{order.Number}";
        var alertAdded = false;
        if (
            userIsAdmin is not true
            && (
                userIsAdmin is false
                || await db
                    .Users.Where(u => u.Id == order.UserId)
                    .Select(u => u.Role)
                    .FirstAsync(ct) != "admin"
            )
        )
        {
            db.Alerts.Add(
                new Alert
                {
                    UserId = order.UserId,
                    Kind = AlertKinds.OrderStatus,
                    Title = title,
                    Body = body,
                    Href = href,
                    CreatedAt = at,
                }
            );
            alertAdded = true;
        }
        return new OrderMove(order, title, body, href, alertAdded);
    }

    /// After the commit: notification cache, optionally the sales/catalog tags, and every realtime push in one dispatch.
    /// Pass <paramref name="invalidateTags"/> false when the caller invalidates the tags itself.
    public async Task AfterCommitAsync(
        IReadOnlyList<OrderMove> moves,
        bool invalidateTags,
        CancellationToken ct
    )
    {
        if (moves.Count == 0)
            return;
        await cache.RemoveByTagAsync(StoreCache.Orders, ct);
        foreach (var uid in moves.Select(m => m.Order.UserId).Distinct())
            await cache.RemoveByTagAsync(StoreCache.UserOrders(uid), ct);
        await NotificationsCache.InvalidateAsync(
            cache,
            moves.Where(m => m.AlertAdded).Select(m => m.Order.UserId).Distinct(),
            ct
        );
        if (invalidateTags)
        {
            // Every status change moves paid revenue, the low-stock list or both.
            await cache.RemoveByTagAsync(StoreCache.Sales, ct);
            await cache.RemoveByTagAsync(StoreCache.Catalog, ct);
        }
        await realtime.PushAsync(
            [
                .. moves.SelectMany(m =>
                    new[]
                    {
                        RealtimeEvents.OrderChanged(m.Order),
                        RealtimeEvents.OrderTimeline(m.Order.UserId, m.Order.Number),
                        RealtimeEvents.Notification(m.Order.UserId, m.Title, m.Body, m.Href),
                    }
                ),
            ],
            ct
        );
    }

    /// Cancelling returns the reserved stock; the ledger gets a matching upside movement per item.
    /// Several orders are released together: one item query and one stock update per distinct product.
    public async Task ReleaseStockAsync(
        IReadOnlyCollection<Order> cancelled,
        DateTime at,
        CancellationToken ct
    )
    {
        if (cancelled.Count == 0)
            return;
        var byId = cancelled.ToDictionary(o => o.Id);
        var ids = byId.Keys.ToList();
        var items = await db
            .OrderItems.AsNoTracking()
            .Where(i => ids.Contains(i.OrderId) && i.ProductId != Guid.Empty)
            .Select(i => new
            {
                i.OrderId,
                i.ProductId,
                i.Qty,
            })
            .ToListAsync(ct);
        foreach (var item in items)
            db.StockMovements.Add(
                new StockMovement
                {
                    ProductId = item.ProductId,
                    Delta = item.Qty,
                    Reason = StockReasons.Release,
                    Note = $"Released: order {byId[item.OrderId].Number} cancelled",
                    OrderId = item.OrderId,
                    At = at,
                }
            );
        foreach (var product in items.GroupBy(i => i.ProductId))
        {
            var qty = product.Sum(i => i.Qty);
            await db
                .Products.IgnoreQueryFilters()
                .Where(p => p.Id == product.Key)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock + qty), ct);
        }
    }

    // ------------------------------------------------------------ numbering

    /// Next order number TL-2026-00001. The advisory lock is transaction scoped, so call this inside the owning transaction.
    public async Task<string> NextOrderNumberAsync(CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtext('techlandier-order-number'))",
            ct
        );
        var prefix = $"TL-{DateTime.UtcNow.Year}-";
        var last = await db
            .Orders.IgnoreQueryFilters()
            .Where(o => o.Number.StartsWith(prefix))
            .OrderByDescending(o => o.Number)
            .Select(o => o.Number)
            .FirstOrDefaultAsync(ct);
        return $"{prefix}{(last is null ? 1 : int.Parse(last[prefix.Length..]) + 1):D5}";
    }

    // ------------------------------------------------------------ admin actions

    public async Task<SaveResult> MoveAsync(
        string number,
        MoveOrderInput input,
        Guid adminId,
        CancellationToken ct
    )
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Number == number, ct);
        if (order is null)
            return SaveResult.Missing;
        if (input.To is null || !await TransitionAsync(order, input.To, input.Note, adminId, ct))
            return SaveResult.Error(
                $"Cannot move order {number} from {order.Status} to {input.To ?? "nothing"}."
            );
        return SaveResult.Success($"Order {number} moved to {input.To}.");
    }

    public async Task<SaveResult> RefundAsync(
        string number,
        RefundInput input,
        Guid adminId,
        CancellationToken ct
    )
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Number == number, ct);
        if (order is null)
            return SaveResult.Missing;
        if (order.PaymentStatus != PaymentStatuses.Paid || order.Status == OrderStatuses.Cancelled)
            return SaveResult.Error("Only paid, open orders can be refunded.");
        return await TransitionAsync(
            order,
            OrderStatuses.Cancelled,
            input.Note ?? "Refund issued by support",
            adminId,
            ct
        )
            ? SaveResult.Success($"Order {number} refunded.")
            : SaveResult.Error("Refund failed.");
    }

    public async Task<SaveResult> SettlePaymentAsync(Guid id, Guid adminId, CancellationToken ct)
    {
        var payment = await db
            .Payments.Include(p => p.Order)
            .FirstOrDefaultAsync(p => p.Id == id, ct);
        if (payment is null)
            return SaveResult.Missing;
        if (payment.Status == PaymentStatuses.Paid)
            return SaveResult.Info("That payment is already settled.");
        if (payment.Status == PaymentStatuses.Refunded)
            return SaveResult.Error("That payment was refunded.");
        // A claim, not a read-then-write: only a pending payment settles, so two admins clicking together agree on one.
        var claimed = await db
            .Payments.Where(p => p.Id == id && p.Status == PaymentStatuses.Pending)
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(p => p.Status, PaymentStatuses.Paid)
                        .SetProperty(p => p.PaidAt, DateTime.UtcNow),
                ct
            );
        if (claimed == 0)
            return SaveResult.Error("That payment was refunded.");
        await db.Entry(payment).ReloadAsync(ct);
        if (payment.Order.Status == OrderStatuses.Pending)
            await TransitionAsync(
                payment.Order,
                OrderStatuses.Paid,
                "Payment verified by admin",
                adminId,
                ct
            );
        else
            await cache.RemoveByTagAsync(StoreCache.Sales, ct);
        return SaveResult.Success("Payment settled.");
    }
}
