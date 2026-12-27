using Inertia.Net;
using Microsoft.EntityFrameworkCore;
using TechLandier.Data;
using TechLandier.Infrastructure;

namespace TechLandier.Features;

/// Customer BNPL dashboard: plans and installments, instant installment payment, plan guardrails.
public sealed class CreditService(
    AppDb db,
    IJobOutbox jobs,
    RealtimeEvents realtime,
    IHostEnvironment env,
    IInertiaCache cache
)
{
    const int PageSize = 25;
    const string OverdueFilter = "overdue"; // not a plan status: plans that have an overdue installment

    static readonly string[] PlanFilters =
    [
        PayPlanStatuses.Active,
        PayPlanStatuses.Completed,
        PayPlanStatuses.Defaulted,
        PayPlanStatuses.Cancelled,
    ];

    public static IQueryable<PlanView> PlanViews(AppDb db, IQueryable<PayPlan> plans) =>
        plans
            .AsNoTracking()
            .OrderByDescending(p => p.StartedAt)
            .Select(p => new PlanView(
                p.Id,
                p.InstallmentCount,
                p.AmountPerInstallment,
                p.FeeTotal,
                p.Status,
                p.StartedAt,
                p.CompletedAt,
                p.Order.Number,
                p.Order.Items.OrderBy(i => i.Name).Select(i => i.Name).FirstOrDefault() ?? "",
                db.Installments.Where(i => i.PlanId == p.Id)
                    .OrderBy(i => i.Number)
                    .Select(i => new InstallmentRow(
                        i.Id,
                        i.Number,
                        i.Amount,
                        i.DueDate,
                        i.Status,
                        i.PaidAt
                    ))
                    .ToList()
            ));

    /// Active plan count, and whether an overdue installment (or one past its due date that the cron has not flagged yet) blocks a new plan.
    public async Task<CreditState> StateAsync(Guid uid, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return await db
            .OneRow.Select(_ => new CreditState(
                db.PayPlans.Count(p => p.UserId == uid && p.Status == PayPlanStatuses.Active),
                db.Installments.Any(i =>
                    i.Plan.UserId == uid
                    && (
                        i.Status == InstallmentStatuses.Overdue
                        || (i.Status == InstallmentStatuses.Due && i.DueDate < today)
                    )
                )
            ))
            .FirstAsync(ct);
    }

    public async Task<(List<PlanView> Plans, bool Blocked)> AccountAsync(
        Guid uid,
        CancellationToken ct
    )
    {
        // Newest 50 plans: a customer holds at most two active ones, so older history is the only thing this trims.
        var plans = await PlanViews(db, db.PayPlans.Where(p => p.UserId == uid))
            .Take(50)
            .ToListAsync(ct);
        var state = await StateAsync(uid, ct);
        return (plans, state.Blocked || state.PlanCount >= 2);
    }

    public async Task<SaveResult> PayInstallmentAsync(Guid uid, Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Serialize payments on this customer's plans with checkout and cancellation. Two concurrent
        // final payments must not both see an outstanding balance and miss payoff.
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({uid.ToString()}))",
            ct
        );
        var installment = await db
            .Installments.Include(i => i.Plan)
            .ThenInclude(p => p.Order)
            .FirstOrDefaultAsync(i => i.Id == id && i.Plan.UserId == uid, ct);
        if (installment is null)
            return SaveResult.Missing;
        if (installment.Status == InstallmentStatuses.Paid)
            return SaveResult.Info("That installment is already paid.");
        if (installment.Status == InstallmentStatuses.Waived)
            return SaveResult.Info("That installment was waived.");
        var plan = installment.Plan;
        if (plan.Status != PayPlanStatuses.Active)
            return SaveResult.Error("That plan is not active.");

        var now = DateTime.UtcNow;
        installment.PaidAt = now;
        installment.Status = InstallmentStatuses.Paid;
        installment.PaymentRef = $"{(env.IsDevelopment() ? "simulated" : "pay")}-{now.Ticks}";
        db.Alerts.Add(
            new Alert
            {
                UserId = uid,
                Kind = AlertKinds.InstallmentDue,
                Title = $"Installment {installment.Number} paid",
                Body =
                    $"{Pricing.Show(installment.Amount)} for the plan on order {plan.Order.Number}.",
                Href = "/account/credit",
            }
        );
        // The plan completes when every other installment is settled too.
        if (
            !await db.Installments.AnyAsync(
                i =>
                    i.PlanId == plan.Id
                    && i.Id != id
                    && i.Status != InstallmentStatuses.Paid
                    && i.Status != InstallmentStatuses.Waived,
                ct
            )
        )
        {
            plan.Status = PayPlanStatuses.Completed;
            plan.CompletedAt = now;
        }
        await db.SaveInboxAsync(jobs, ct);
        await jobs.StageAsync(db, new InstallmentPaidEmail(id), ct);
        await jobs.StageAsync(db, new PlanProgress(plan.Id, id), ct);
        await tx.CommitAsync(ct);
        await NotificationsCache.InvalidateAsync(cache, uid, ct);
        // The admin KPI exposure drops as installments settle.
        await cache.RemoveByTagAsync(StoreCache.Sales, ct);

        await realtime.NotifyUserAsync(
            uid,
            "Installment paid",
            $"Installment {installment.Number} of {plan.InstallmentCount} paid.",
            "/account/credit",
            ct
        );
        await realtime.OrderTimelineUpdatedAsync(uid, plan.Order.Number, ct);
        return SaveResult.Success($"Installment {installment.Number} paid.");
    }

    public async Task<AdminPlanDetail?> AdminDetailAsync(Guid id, CancellationToken ct)
    {
        var customer = await db
            .PayPlans.AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new
            {
                p.Order.Number,
                p.User.Name,
                p.User.Email,
            })
            .FirstOrDefaultAsync(ct);
        if (customer is null)
            return null;
        var plan = await PlanViews(db, db.PayPlans.Where(p => p.Id == id)).FirstAsync(ct);
        return new AdminPlanDetail(customer.Number, customer.Name, customer.Email, plan);
    }

    public async Task<Page<AdminPlanRow>> AdminPlansAsync(
        string? status,
        PageRequest page,
        CancellationToken ct
    )
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var query = db.PayPlans.AsNoTracking();
        if (status == OverdueFilter)
            query = query.Where(p =>
                db.Installments.Any(i =>
                    i.PlanId == p.Id
                    && (
                        i.Status == InstallmentStatuses.Overdue
                        || i.Status == InstallmentStatuses.Due
                    )
                    && i.DueDate < today
                )
            );
        else if (status is not null && PlanFilters.Contains(status))
            query = query.Where(p => p.Status == status);
        return await query
            .OrderByDescending(p => p.StartedAt)
            .Select(p => new AdminPlanRow(
                p.Id,
                p.Status,
                p.InstallmentCount,
                p.AmountPerInstallment,
                p.FeeTotal,
                p.StartedAt,
                p.CompletedAt,
                p.Order.Number,
                p.User.Name,
                p.User.Email,
                // Arrears: unpaid installments already past their due date (not merely scheduled ones).
                db.Installments.Count(i =>
                    i.PlanId == p.Id
                    && (
                        i.Status == InstallmentStatuses.Overdue
                        || i.Status == InstallmentStatuses.Due
                    )
                    && i.DueDate < today
                ),
                db.Installments.Count(i =>
                    i.PlanId == p.Id
                    && (
                        i.Status == InstallmentStatuses.Due
                        || i.Status == InstallmentStatuses.Overdue
                    )
                )
            ))
            .ToPageAsync(page with { PerPage = PageSize }, ct: ct);
    }
}
