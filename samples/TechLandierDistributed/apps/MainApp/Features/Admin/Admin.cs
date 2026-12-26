using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using TechLandier.Infrastructure;
using TechLandierDistributed.MainApp;

namespace TechLandier.Features;

public static class Admin
{
    public static void MapAdmin(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin")
            .RequireAuthorization("admin")
            .RequireRateLimiting("writes");
        admin.MapGet("/", Overview).WithName("admin.index");
        admin.MapGet("/analytics", Analytics).WithName("admin.analytics");

        var catalog = admin.MapGroup("/catalog");
        catalog.MapGet("/", Catalog).WithName("admin.catalog.index");
        catalog.MapGet("/{id:guid}", Product).WithName("admin.catalog.show");
        catalog
            .MapPost(
                "/",
                async (
                    ProductInput input,
                    ClaimsPrincipal user,
                    AdminService svc,
                    CancellationToken ct
                ) => await svc.CreateProductAsync(input, user.UserId(), ct)
            )
            .WithName("admin.catalog.store");
        catalog
            .MapPost(
                "/{id:guid}",
                async (
                    Guid id,
                    ProductInput input,
                    ClaimsPrincipal user,
                    AdminService svc,
                    CancellationToken ct
                ) => await svc.EditProductAsync(id, input, user.UserId(), ct)
            )
            .WithName("admin.catalog.update");
        catalog
            .MapPost(
                "/{id:guid}/restock",
                async (
                    Guid id,
                    RestockInput input,
                    ClaimsPrincipal user,
                    AdminService svc,
                    CancellationToken ct
                ) => await svc.RestockAsync(id, input, user.UserId(), ct)
            )
            .WithName("admin.catalog.restock");

        admin
            .MapPost(
                "/categories",
                async (CategoryInput input, AdminService svc, CancellationToken ct) =>
                    await svc.CreateCategoryAsync(input, ct)
            )
            .WithName("admin.categories.store");
        admin
            .MapPost(
                "/categories/{id:guid}",
                async (Guid id, CategoryInput input, AdminService svc, CancellationToken ct) =>
                    await svc.EditCategoryAsync(id, input, ct)
            )
            .WithName("admin.categories.update");
    }

    // The KPI loaders are independent queries on their own contexts. The attention counts stay uncached
    // so SignalR-triggered reloads always show live numbers. Every visible prop listens on the admins
    // channel, so a dashboard refreshes itself when the worker publishes after a services' commit.
    static IResult Overview(string? range, AdminService admin, SalesService sales)
    {
        var days = range == "7" ? 7 : 30;
        return Render(
            "admin/Index",
            new InertiaProps
            {
                ["range"] = days,
                ["kpis"] = Defer(async ct => await admin.KpisAsync(days, ct), "kpis")
                    .Parallel()
                    .Cache(
                        $"admin:kpis:{days}",
                        StoreCache.SalesFreshFor,
                        StoreCache.SalesStaleFor,
                        [StoreCache.Sales, StoreCache.Catalog]
                    )
                    .Live(LiveEvents.AdminPulse()),
                ["revenueSeries"] = Defer(async ct => await sales.SeriesAsync(days, ct), "kpis")
                    .Parallel()
                    .Cache(
                        $"sales:series:{days}",
                        StoreCache.SalesFreshFor,
                        StoreCache.SalesStaleFor,
                        [StoreCache.Sales]
                    )
                    .Live(LiveEvents.AdminPulse()),
                ["lowStock"] = Defer(admin.LowStockAsync, "kpis")
                    .Parallel()
                    .Cache(
                        "admin:low-stock",
                        StoreCache.SalesFreshFor,
                        StoreCache.SalesStaleFor,
                        [StoreCache.Catalog]
                    )
                    .Live(LiveEvents.AdminPulse()),
                ["attention"] = Defer(admin.AttentionAsync, "kpis")
                    .Parallel()
                    .Live(LiveEvents.AdminPulse()),
            }
        );
    }

    static IResult Analytics(string? range, SalesService sales)
    {
        var days = range is "7" or "90" ? int.Parse(range) : 30;
        return Render(
            "admin/Analytics",
            new InertiaProps
            {
                ["range"] = days,
                ["kpis"] = Defer(async ct => await sales.KpisAsync(days, ct), "kpis")
                    .Cache(
                        $"sales:kpis:{days}",
                        StoreCache.SalesFreshFor,
                        StoreCache.SalesStaleFor,
                        [StoreCache.Sales]
                    )
                    .SendWhenCached()
                    .Timeout(TimeSpan.FromSeconds(5))
                    .Parallel()
                    .Live(LiveEvents.AdminPulse()),
                ["series"] = Defer(async ct => await sales.SeriesAsync(days, ct), "charts")
                    .Cache(
                        $"sales:series:{days}",
                        StoreCache.SalesFreshFor,
                        StoreCache.SalesStaleFor,
                        [StoreCache.Sales]
                    )
                    .Timeout(TimeSpan.FromSeconds(5))
                    .Parallel()
                    .Live(LiveEvents.AdminPulse()),
                ["topProducts"] = Defer(
                        async ct => await sales.TopProductsAsync(days, ct),
                        "charts"
                    )
                    .Cache(
                        $"sales:top-products:{days}",
                        StoreCache.SalesFreshFor,
                        StoreCache.SalesStaleFor,
                        [StoreCache.Sales]
                    )
                    .Timeout(TimeSpan.FromSeconds(5))
                    .Parallel()
                    .Live(LiveEvents.AdminPulse()),
                ["categoryShare"] = Defer(
                        async ct => await sales.CategoryShareAsync(days, ct),
                        "charts"
                    )
                    .Cache(
                        $"sales:category-share:{days}",
                        StoreCache.SalesFreshFor,
                        StoreCache.SalesStaleFor,
                        [StoreCache.Sales]
                    )
                    .Timeout(TimeSpan.FromSeconds(5))
                    .Parallel()
                    .Live(LiveEvents.AdminPulse()),
            }
        );
    }

    // `?edit=<id>` links from before the product page existed still land on it.
    static async Task<IResult> Catalog(
        string? q,
        string? status,
        int? page,
        [FromQuery] string? edit,
        AdminService svc,
        CancellationToken ct
    )
    {
        if (Guid.TryParse(edit, out var editId))
            return Results.Redirect($"/admin/catalog/{editId}");
        // Plain status and page views are cached (every product, category and stock change drops the catalog tag); a text search is
        // the long tail and stays live. One read feeds the three props.
        if (!string.IsNullOrWhiteSpace(q))
        {
            var live = await svc.GetCatalogAsync(q, status, page, ct);
            return Render(
                "admin/Catalog",
                new InertiaProps
                {
                    ["products"] = live.Products,
                    ["q"] = q,
                    ["status"] = status ?? "all",
                    ["counts"] = live.Counts,
                    ["categories"] = live.Categories,
                }
            );
        }

        var shared = new SharedProps<AdminService, CatalogData>(
            async (service, token) => await service.GetCatalogAsync(q, status, page, token)
        );
        var key = $"admin:catalog:{status}:{page}";
        return Render(
            "admin/Catalog",
            new InertiaProps
            {
                ["products"] = shared.Part(
                    d => d.Products,
                    $"{key}:products",
                    StoreCache.SalesFreshFor,
                    StoreCache.SalesStaleFor,
                    StoreCache.Catalog
                ),
                ["q"] = "",
                ["status"] = status ?? "all",
                ["counts"] = shared.Part(
                    d => d.Counts,
                    $"{key}:counts",
                    StoreCache.SalesFreshFor,
                    StoreCache.SalesStaleFor,
                    StoreCache.Catalog
                ),
                ["categories"] = shared.Part(
                    d => d.Categories,
                    $"{key}:categories",
                    StoreCache.SalesFreshFor,
                    StoreCache.SalesStaleFor,
                    StoreCache.Catalog
                ),
            }
        );
    }

    static async Task<IResult> Product(Guid id, AdminService svc, CancellationToken ct)
    {
        if (await svc.ProductAsync(id, ct) is not { } detail)
            return RouteResults.NotFoundPage();
        return Render(
            "admin/Product",
            new InertiaProps
            {
                ["detail"] = detail,
                ["categories"] = await svc.CategoriesAsync(ct),
                ["movements"] = await svc.MovementsAsync(id, ct),
            }
        );
    }
}
