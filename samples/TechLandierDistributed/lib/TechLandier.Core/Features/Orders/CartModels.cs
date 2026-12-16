namespace TechLandier.Features;

// A saved checkout holds one product, matching the store's one-product order contract.
public sealed class ShoppingCart
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public Guid ProductId { get; set; }
    public int Qty { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public int OfferPercent { get; set; }
}

public sealed record SaveCart(Guid ProductId, int Qty);
