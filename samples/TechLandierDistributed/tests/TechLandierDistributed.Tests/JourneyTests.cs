using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Runwick;
using TechLandier.Features;
using TechLandier.Infrastructure;

namespace TechLandier.Tests;

public sealed class JourneyTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Concurrent_marketing_cannot_exceed_budget_or_suppress_order_updates()
    {
        var (_, uid) = await app.SignUpAsync("budget@example.test");
        async Task<bool> Deliver(string kind)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TechLandier.Data.AppDb>();
            var jobs = scope.ServiceProvider.GetRequiredService<IJobOutbox>();
            await using var tx = await db.Database.BeginTransactionAsync();
            var sent = await jobs.NotifyAsync(
                db,
                uid,
                kind,
                "Update",
                "Details",
                "/account",
                CancellationToken.None
            );
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return sent;
        }
        var sent = await Task.WhenAll(
            Enumerable
                .Range(0, 6)
                .Select(async i =>
                    await Deliver(i % 2 == 0 ? AlertKinds.Promo : AlertKinds.Knowledge)
                )
        );
        Assert.Equal(3, sent.Count(s => s));
        Assert.True(await Deliver(AlertKinds.OrderStatus));
        await app.QueryAsync(async db =>
            await db
                .Alerts.Where(a => a.UserId == uid)
                .ExecuteUpdateAsync(s =>
                    s.SetProperty(a => a.CreatedAt, DateTime.UtcNow.AddDays(-5))
                )
        );
        Assert.True(await Deliver(AlertKinds.Promo));
    }

    [Fact]
    public async Task Resumed_cart_skips_stale_reminder_and_grants_one_offer()
    {
        var (_, uid) = await app.SignUpAsync("recover@example.test");
        var product = await app.SeedProductAsync("Recovery phone");
        var cart = new ShoppingCart
        {
            UserId = uid,
            ProductId = product.ProductId,
            Qty = 1,
            CreatedAt = DateTime.UtcNow.AddHours(-25),
        };
        await app.QueryAsync(async db =>
        {
            db.ShoppingCarts.Add(cart);
            db.Add(new StoreSettings { CartDiscountPercent = 12 });
            return await db.SaveChangesAsync();
        });
        using var worker = await app.StartWorkerAsync();
        var client = app.Services.GetRequiredService<IWorkflowClient>();
        var options = new WorkflowStartOptions { BusinessId = $"cart-{cart.Id:N}" };
        var start = await client.StartAsync(new RecoverCart(cart.Id), options);
        var duplicate = await client.StartAsync(new RecoverCart(cart.Id), options);
        Assert.Equal(start.RunId, duplicate.RunId);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (
            !await app.QueryAsync(async db =>
                await db.ShoppingCarts.AnyAsync(c => c.Id == cart.Id && c.OfferPercent == 12)
            )
        )
            await Task.Delay(100, timeout.Token);
        var alert = await app.QueryAsync(async db =>
            await db.Alerts.SingleAsync(a => a.UserId == uid)
        );
        Assert.Contains("12%", alert.Title);
        Assert.Equal($"/buy/{product.ProductId}?qty=1", alert.Href);
    }
}
