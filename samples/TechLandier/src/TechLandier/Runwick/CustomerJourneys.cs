using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Runwick;
using Runwick.Postgres;
using TechLandier.Data;
using TechLandier.Features;

namespace TechLandier.Infrastructure;

[WorkflowName("customer.onboarding", Version = 1)]
public sealed record OnboardCustomer(Guid UserId) : IWorkflow<int>;

[WorkflowName("checkout.recovery", Version = 1)]
public sealed record RecoverCart(Guid CartId) : IWorkflow<string>;

[WorkflowName("credit.schedule", Version = 1)]
public sealed record FollowPlan(Guid PlanId) : IWorkflow<string>;

// The alert, its live reload job and the Runwick checkpoint commit together. No duplicate
// inbox rows if the worker exits between the business write and the next activation.
public static class JourneySteps
{
    public static async Task<T> CommitAsync<T>(
        this IWorkflowContext wf,
        IJobOutbox jobs,
        string name,
        Func<AppDb, CancellationToken, Task<T>> action
    ) =>
        await wf.StepInTransactionAsync(
            name,
            async (tx, step) =>
            {
                var ct = step.CancellationToken;
                await using var db = new AppDb(
                    new DbContextOptionsBuilder<AppDb>().UseNpgsql(tx.Connection!).Options
                );
                await db.Database.UseTransactionAsync(tx, ct);
                var result = await action(db, ct);
                await db.SaveInboxAsync(jobs, ct);
                return result;
            }
        );

    public static async Task<bool> NotifyAsync(
        this IJobOutbox jobs,
        AppDb db,
        Guid uid,
        string kind,
        string title,
        string body,
        string href,
        CancellationToken ct
    )
    {
        if (kind is AlertKinds.Promo or AlertKinds.Knowledge)
        {
            // Serialize the rolling budget across concurrent carts and onboarding on every worker.
            // Only inbox education and promotions count; payment and fulfillment must always get through.
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtext({uid.ToString()}))",
                ct
            );
            var since = DateTime.UtcNow.AddDays(-4);
            if (
                await db
                    .Alerts.Where(a =>
                        a.UserId == uid
                        && a.CreatedAt > since
                        && (a.Kind == AlertKinds.Promo || a.Kind == AlertKinds.Knowledge)
                    )
                    .Take(3)
                    .CountAsync(ct) >= 3
            )
                return false;
        }
        db.Alerts.Add(
            new Alert
            {
                UserId = uid,
                Kind = kind,
                Title = title,
                Body = body,
                Href = href,
            }
        );
        var message = RealtimeEvents.Notification(uid, title, body, href);
        await jobs.StageAsync(
            db,
            new RealtimePush(
                message.Method,
                JsonSerializer.SerializeToElement(message.Payload, JsonSerializerOptions.Web),
                message.Group,
                message.UserId
            ),
            ct
        );
        return true;
    }
}

public sealed class OnboardingHandler(IJobOutbox jobs) : IWorkflowHandler<OnboardCustomer, int>
{
    public async Task<int> RunAsync(
        OnboardCustomer input,
        IWorkflowContext wf,
        CancellationToken ct
    )
    {
        // One business ID per verified customer, three touches total, no catch-up burst.
        var delivered = 0;
        for (var i = 0; i < 3; i++)
        {
            if (i > 0)
                await wf.SleepAsync("breathing-room", TimeSpan.FromDays(2));
            var sent = await wf.CommitAsync(
                jobs,
                "welcome-tip",
                async (db, token) =>
                {
                    var id = input.UserId;
                    if (
                        !await db.Users.AnyAsync(
                            u => u.Id == id && u.EmailVerifiedAt != null && u.Role == "customer",
                            token
                        )
                    )
                        return false;
                    var (title, body, href) = i switch
                    {
                        0 => (
                            "Welcome to TechLandier",
                            "Save a checkout for later or track your purchases and receipts in Orders.",
                            "/account/orders"
                        ),
                        1 => (
                            "Plan your payments",
                            "Compare the total fee before splitting a purchase. Your next payment date is always in Credit.",
                            "/account/credit"
                        ),
                        _ => (
                            "Explore this week’s deals",
                            "Compare current offers before you choose your next device.",
                            "/deals"
                        ),
                    };
                    return await jobs.NotifyAsync(
                        db,
                        id,
                        i == 2 ? AlertKinds.Promo : AlertKinds.Knowledge,
                        title,
                        body,
                        href,
                        token
                    );
                }
            );
            if (sent)
                delivered++;
        }
        return delivered;
    }
}

public sealed class CartRecoveryHandler(IDbContextFactory<AppDb> dbs, IJobOutbox jobs)
    : IWorkflowHandler<RecoverCart, string>
{
    public async Task<string> RunAsync(RecoverCart input, IWorkflowContext wf, CancellationToken ct)
    {
        var created = await wf.StepAsync(
            "saved",
            async step =>
            {
                await using var db = await dbs.CreateDbContextAsync(step.CancellationToken);
                return await db
                    .ShoppingCarts.Where(c => c.Id == input.CartId)
                    .Select(c => (DateTime?)c.CreatedAt)
                    .SingleOrDefaultAsync(step.CancellationToken);
            }
        );
        if (created is null)
            return "closed";
        var start = new DateTimeOffset(created.Value);
        foreach (var hours in new[] { 4, 24, 72 })
        {
            await wf.SleepUntilAsync("cart-age", start.AddHours(hours));
            var status = await wf.CommitAsync(
                jobs,
                "check-cart",
                async (db, token) =>
                {
                    var owner = await db
                        .ShoppingCarts.Where(c => c.Id == input.CartId)
                        .Select(c => (Guid?)c.UserId)
                        .SingleOrDefaultAsync(token);
                    if (owner is not Guid uid)
                        return "closed";
                    await db.Database.ExecuteSqlAsync(
                        $"SELECT pg_advisory_xact_lock(hashtext({uid.ToString()}))",
                        token
                    );
                    var cart = await db.ShoppingCarts.SingleOrDefaultAsync(
                        c => c.Id == input.CartId,
                        token
                    );
                    if (cart is null)
                        return "closed";
                    if (hours == 72 || DateTime.UtcNow >= cart.CreatedAt.AddDays(3))
                    {
                        db.ShoppingCarts.Remove(cart);
                        return "expired";
                    }
                    if (hours == 4 && DateTime.UtcNow >= cart.CreatedAt.AddDays(1))
                        return "open";
                    var product = await db
                        .Products.Where(p => p.Id == cart.ProductId && p.Stock >= cart.Qty)
                        .Select(p => p.Name)
                        .SingleOrDefaultAsync(token);
                    if (product is null)
                        return "open";
                    if (hours == 24)
                    {
                        cart.OfferPercent = await db.Set<StoreSettings>()
                            .Select(s => s.CartDiscountPercent)
                            .FirstOrDefaultAsync(token);
                        if (cart.OfferPercent == 0)
                            return "open";
                    }
                    await jobs.NotifyAsync(
                        db,
                        uid,
                        AlertKinds.Promo,
                        hours == 4 ? "Your saved checkout" : $"Save an extra {cart.OfferPercent}%",
                        $"Resume checkout for {product}. Stock is not reserved.",
                        $"/buy/{cart.ProductId}?qty={cart.Qty}",
                        token
                    );
                    return "open";
                }
            );
            if (status != "open")
                return status;
        }
        return "expired";
    }
}

// Payments wake the same durable schedule, including early or out-of-order installments.
public sealed record PlanProgress(Guid PlanId, Guid InstallmentId) : IQueueJob;

public sealed class PlanProgressHandler(IWorkflowClient workflows) : IJobHandler<PlanProgress>
{
    public async Task HandleAsync(PlanProgress job, CancellationToken ct)
    {
        var start = await workflows.StartAsync(
            new FollowPlan(job.PlanId),
            new WorkflowStartOptions { BusinessId = $"plan-{job.PlanId:N}" },
            ct
        );
        await workflows.SignalAsync(
            start.RunId,
            "payment",
            job.InstallmentId,
            $"paid-{job.InstallmentId:N}",
            ct: ct
        );
    }
}

public sealed class PlanHandler(IJobOutbox jobs) : IWorkflowHandler<FollowPlan, string>
{
    public sealed record Balance(string Status, Guid? Notified, TimeSpan Wait);

    public async Task<string> RunAsync(FollowPlan input, IWorkflowContext wf, CancellationToken ct)
    {
        var notified = new List<Guid>();
        while (true)
        {
            var balance = await wf.CommitAsync(
                jobs,
                "check-balance",
                async (db, token) =>
                {
                    var plan = await db
                        .PayPlans.AsNoTracking()
                        .SingleOrDefaultAsync(p => p.Id == input.PlanId, token);
                    if (plan is null)
                        return new Balance("removed", null, TimeSpan.Zero);
                    if (plan.Status == PayPlanStatuses.Completed)
                        await jobs.NotifyAsync(
                            db,
                            plan.UserId,
                            AlertKinds.InstallmentDue,
                            "Plan paid off",
                            $"All {plan.InstallmentCount} installments are settled. View your payment history in Credit.",
                            "/account/credit",
                            token
                        );
                    if (plan.Status != PayPlanStatuses.Active)
                        return new Balance(plan.Status, null, TimeSpan.Zero);

                    // Early heads-up complements daily due/overdue mail. Never replay a backlog of old reminders.
                    var now = DateTime.UtcNow;
                    var today = DateOnly.FromDateTime(now);
                    var item = await db
                        .Installments.Where(i =>
                            i.PlanId == input.PlanId
                            && i.Status == InstallmentStatuses.Due
                            && i.DueDate > today
                            && !notified.Contains(i.Id)
                        )
                        .OrderBy(i => i.Number)
                        .FirstOrDefaultAsync(token);
                    if (item is null)
                        return new Balance(plan.Status, null, TimeSpan.FromDays(30));
                    var until = item.DueDate.ToDateTime(TimeOnly.MinValue).AddDays(-5) - now;
                    if (until > TimeSpan.Zero)
                        return new Balance(plan.Status, null, until);
                    await jobs.NotifyAsync(
                        db,
                        plan.UserId,
                        AlertKinds.InstallmentDue,
                        $"Installment {item.Number} of {plan.InstallmentCount}",
                        $"{Pricing.Show(item.Amount)} is due on {item.DueDate:yyyy-MM-dd}.",
                        "/account/credit",
                        token
                    );
                    return new Balance(plan.Status, item.Id, TimeSpan.Zero);
                }
            );
            if (balance.Status != PayPlanStatuses.Active)
                return balance.Status;
            if (balance.Notified is Guid id)
                notified.Add(id);
            else
                await wf.ReadEventAsync<Guid>("payment", balance.Wait);
        }
    }
}
