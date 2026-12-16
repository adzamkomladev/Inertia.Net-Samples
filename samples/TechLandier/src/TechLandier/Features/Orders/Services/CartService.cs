using Microsoft.EntityFrameworkCore;
using Runwick;
using TechLandier.Data;
using TechLandier.Infrastructure;

namespace TechLandier.Features;

public sealed class CartService(AppDb db, IJobOutbox jobs)
{
    public async Task<SaveResult> SaveAsync(SaveCart input, Guid uid, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Same per-customer lock as checkout and recovery: a save cannot revive a consumed offer.
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({uid.ToString()}))",
            ct
        );
        if (
            input.Qty is < 1 or > 10
            || !await db.Products.AnyAsync(p => p.Id == input.ProductId && p.Stock >= input.Qty, ct)
        )
            return SaveResult.Error("That quantity is unavailable.");
        var cart = await db.ShoppingCarts.SingleOrDefaultAsync(
            c => c.UserId == uid && c.ProductId == input.ProductId,
            ct
        );
        if (cart != null && cart.CreatedAt <= DateTime.UtcNow.AddDays(-3))
        {
            db.ShoppingCarts.Remove(cart);
            await db.SaveChangesAsync(ct);
            cart = null;
        }
        if (cart is null)
        {
            cart = new ShoppingCart { UserId = uid, ProductId = input.ProductId };
            db.ShoppingCarts.Add(cart);
            await jobs.StageAsync(
                db,
                WorkflowStartIntent.For(new RecoverCart(cart.Id), $"cart-{cart.Id:N}"),
                ct
            );
        }
        cart.Qty = input.Qty;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return SaveResult.Success("Checkout saved. Look for a reminder in your inbox.");
    }

    public async Task<int> OfferAsync(Guid uid, Guid productId, CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow.AddDays(-3);
        return await db
            .ShoppingCarts.Where(c =>
                c.UserId == uid && c.ProductId == productId && c.CreatedAt > cutoff
            )
            .Select(c => c.OfferPercent)
            .SingleOrDefaultAsync(ct);
    }
}
