using TechLandier.Infrastructure;

namespace TechLandier.Features;

public static class Store
{
    // Only routes that opt in with WithSsrCache are warmed. Anonymous storefront pages use these values.
    static readonly TimeSpan SsrFreshFor = TimeSpan.FromSeconds(300);
    static readonly TimeSpan SsrStaleFor = TimeSpan.FromSeconds(60);

    public static void MapStore(this IEndpointRouteBuilder app)
    {
        var prewarm = app.ServiceProvider.GetRequiredService<SsrPrewarmRoutes>();
        app.MapGet("/", Home).WithName("home");
        prewarm.Add("/");
        app.MapGet(
            "/pwa/products/{id:guid}",
            async (Guid id, StoreService store, CancellationToken ct) =>
                await store.OfflineTextAsync(id, ct) is { } text
                    ? Results.Text(text, "text/plain")
                    : Results.NotFound()
        );
        app.MapGet("/products", Products).WithName("products.index");
        prewarm.Add("/products");
        app.MapGet("/products/{slug}", Show).WithName("products.show");
        // Show.vue posts here after mount, so cached or prefetched visits still count as a view.
        app.MapPost(
                "/products/{id:guid}/view",
                (Guid id, HttpContext ctx, ViewTracker views) =>
                {
                    views.Track(ctx, id);
                    return Results.Accepted();
                }
            )
            .RequireRateLimiting("views")
            .WithName("products.view");
        app.MapGet("/deals", Deals).WithName("deals.index");
        prewarm.Add("/deals");
        app.MapInertia("/about", "pages/About").WithName("pages.about");
        app.MapGet(
                "/support/policy",
                async (StoreService store, HttpContext ctx, CancellationToken ct) =>
                {
                    var page = Render(
                        "pages/Policy",
                        new InertiaProps { ["zones"] = await store.ActiveZonesAsync(ct) }
                    );
                    return ctx.User.Identity?.IsAuthenticated == true
                        ? page
                        : page.WithSsrCache(SsrFreshFor, SsrStaleFor);
                }
            )
            .WithName("pages.policy");
        prewarm.Add("/support/policy");
    }

    // The three rails are independent queries, each on its own context, so they load together on the first paint (eager, so the server-rendered page has products).
    static InertiaResult Home(StoreService store, ManagementService management, HttpContext ctx)
    {
        var page = Render(
            "Home",
            new InertiaProps
            {
                ["categories"] = Prop(store.CategoryTilesAsync)
                    .Parallel()
                    .Cache(
                        "catalog:categories",
                        StoreCache.CatalogFreshFor,
                        StoreCache.CatalogStaleFor,
                        [StoreCache.Catalog]
                    ),
                ["deals"] = Prop(store.DealsRailAsync)
                    .Parallel()
                    .Cache(
                        "home:deals",
                        StoreCache.RailFreshFor,
                        StoreCache.RailStaleFor,
                        [StoreCache.Home, StoreCache.Catalog]
                    ),
                ["arrivals"] = Prop(store.ArrivalsRailAsync)
                    .Parallel()
                    .Cache(
                        "home:arrivals",
                        StoreCache.RailFreshFor,
                        StoreCache.RailStaleFor,
                        [StoreCache.Home, StoreCache.Catalog]
                    ),
                ["settings"] = Prop(management.SettingsAsync),
            }
        );
        return ctx.User.Identity?.IsAuthenticated == true
            ? page
            : page.WithSsrCache(SsrFreshFor, SsrStaleFor);
    }

    static async Task<IResult> Products(
        [AsParameters] ProductQuery query,
        PageRequest page,
        StoreService store,
        HttpContext ctx,
        CancellationToken ct
    )
    {
        var result = await RenderProductsAsync(query, page, store, ct);
        return result is InertiaResult pageResult && ctx.User.Identity?.IsAuthenticated != true
            ? pageResult.WithSsrCache(SsrFreshFor, SsrStaleFor)
            : result;
    }

    /// <summary>The products page render shared by GET /products and the login POST, which renders it inline after signing in.</summary>
    internal static async Task<IResult> RenderProductsAsync(
        ProductQuery query,
        PageRequest page,
        StoreService store,
        CancellationToken ct
    )
    {
        if (query.SortKey is null)
            return Results.BadRequest("Invalid sort.");
        return Render(
            new ProductsPage(
                Scroll(await store.SearchAsync(query, page, ct), "data"),
                new ProductFilters(
                    query.Q ?? "",
                    query.Category ?? "",
                    query.Min,
                    query.Max,
                    query.InStock,
                    query.SortKey
                ),
                Prop(store.CategoryTilesAsync)
                    .Cache(
                        "catalog:categories",
                        StoreCache.CatalogFreshFor,
                        StoreCache.CatalogStaleFor,
                        [StoreCache.Catalog]
                    )
            )
        );
    }

    static async Task<IResult> Show(
        string slug,
        HttpContext ctx,
        StoreService store,
        ViewTracker views,
        CancellationToken ct
    )
    {
        var product = await store.DetailAsync(p => p.Slug == slug, ct);
        if (product is null)
            return HttpExtensions.NotFoundPage();
        views.Track(ctx, product.Id);
        return Render(
            "products/Show",
            new InertiaProps
            {
                ["product"] = product,
                ["reviews"] = Defer(async c => await store.ReviewsAsync(product.Id, c), "reviews"),
                ["related"] = Defer(
                        async c => await store.RelatedAsync(product.Id, product.CategoryId, c),
                        "related"
                    )
                    .Cache(
                        $"related:{product.Id}",
                        StoreCache.RelatedFreshFor,
                        StoreCache.RelatedStaleFor,
                        [StoreCache.Product(product.Id), StoreCache.Catalog]
                    ),
                ["canReview"] = Defer(
                    async c =>
                        ctx.User.UserIdOrNull() is { } uid
                        && await store.CanReviewAsync(product.Id, uid, c),
                    "reviews"
                ),
            }
        );
    }

    static async Task<IResult> Deals(
        [AsParameters] ProductQuery query,
        PageRequest page,
        StoreService store,
        HttpContext ctx,
        CancellationToken ct
    )
    {
        var pageResult = Render(
            new DealsPage(
                Scroll(await store.DealsAsync(query, page, ct), "data"),
                query.SortKey ?? "chigh"
            )
        );
        return ctx.User.Identity?.IsAuthenticated == true
            ? pageResult
            : pageResult.WithSsrCache(SsrFreshFor, SsrStaleFor);
    }
}
