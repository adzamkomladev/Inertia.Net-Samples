namespace TechLandier.Features;

/// <summary>
/// Tags and lifetimes for the storefront and admin props that are expensive enough to cache. Catalog and order
/// mutations remove their tag; the storefront pages then rebuild on the next request instead of waiting for the TTL.
/// </summary>
public static class StoreCache
{
    public const string Catalog = "catalog";
    public const string Home = "home";
    public const string Sales = "sales";
    /// <summary>Every order list: the admin orders page, and (with <see cref="UserOrders"/>) one customer's own list.</summary>
    public const string Orders = "orders";

    public static readonly TimeSpan CatalogFreshFor = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan CatalogStaleFor = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan RailFreshFor = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan RailStaleFor = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan RelatedFreshFor = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan RelatedStaleFor = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan SalesFreshFor = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan SalesStaleFor = TimeSpan.FromSeconds(30);

    /// <summary>Order lists are the heaviest reads on the primary (per-row delivery, plan and installment subqueries), so they are cached
    /// briefly and dropped by every order change; a short window also covers writes that do not pass through those hooks.</summary>
    public static readonly TimeSpan OrdersFreshFor = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan OrdersStaleFor = TimeSpan.FromSeconds(20);

    public static string UserOrders(Guid userId) => $"orders:{userId}";

    public static string Product(Guid productId) => $"product:{productId}";
}
