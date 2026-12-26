using System.Net;
using Inertia.Net.Testing;
using TechLandier.Data;
using TechLandier.Features;

namespace TechLandier.Tests;

/// Live props are lazy: a live event reloads only the affected prop (a partial reload), not the whole handler.
public sealed class LazyLivePropsTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Cached_analytics_kpis_arrive_with_the_page_while_charts_stay_deferred()
    {
        var (admin, _) = await app.AdminAsync("warm-kpis@example.test");
        const string url = "/admin/analytics?range=7";
        using var first = await app.InertiaGetAsync(admin, url);
        var cold = await first.GetInertiaPageAsync();
        new AssertableInertia(cold).Missing("kpis").HasDeferred("kpis", "kpis");

        var loaded = await cold.LoadDeferredPropsAsync(admin, "kpis");
        new AssertableInertia(loaded).Has("kpis").Missing("series");

        using var second = await app.InertiaGetAsync(admin, url);
        var warm = await second.GetInertiaPageAsync();
        new AssertableInertia(warm)
            .Has("kpis")
            .HasLive("kpis", "private:admins", "AdminPulse")
            .HasDeferred("charts", "series");
        Assert.False(warm.DeferredProps.ContainsKey("kpis"));
        Assert.Equal(loaded.Prop("kpis")!.ToJsonString(), warm.Prop("kpis")!.ToJsonString());
    }

    [Fact]
    public async Task Admin_analytics_declares_the_admin_pulse_channel()
    {
        var (admin, _) = await app.AdminAsync("live-meta@example.test");

        using var response = await app.InertiaGetAsync(admin, "/admin/analytics");
        new AssertableInertia(await response.GetInertiaPageAsync())
            .HasLive("kpis", "private:admins", "AdminPulse")
            .HasLive("series", "private:admins", "AdminPulse")
            .HasLive("topProducts", "private:admins", "AdminPulse")
            .HasLive("categoryShare", "private:admins", "AdminPulse");
    }

    [Fact]
    public async Task Admin_orders_reload_just_the_orders_prop()
    {
        var (admin, _) = await app.AdminAsync("lazy-orders@example.test");

        using (var full = await app.InertiaGetAsync(admin, "/admin/orders"))
        {
            var page = await full.GetInertiaPageAsync();
            Assert.True(page.HasProp("orders"));
            Assert.True(page.HasProp("statusFilter"));
        }

        using var partial = await app.InertiaPartialAsync(
            admin,
            "/admin/orders",
            "admin/Orders",
            "orders"
        );
        var reload = await partial.GetInertiaPageAsync();
        Assert.True(reload.HasProp("orders"));
        Assert.False(reload.HasProp("statusFilter"));
    }

    [Fact]
    public async Task Admin_order_detail_keeps_its_props_and_reloads_one_at_a_time()
    {
        var (admin, _) = await app.AdminAsync("lazy-order@example.test");
        var (_, ownerId) = await app.SignUpAsync("lazy-order-owner@example.test");
        var number = "TL-LZY-" + Guid.NewGuid().ToString("N")[..8];
        await app.QueryAsync(async db =>
        {
            db.Orders.Add(
                new Order
                {
                    Number = number,
                    UserId = ownerId,
                    CheckoutAttemptId = Guid.NewGuid().ToString("N"),
                }
            );
            await db.SaveChangesAsync();
            return 0;
        });

        using (var full = await app.InertiaGetAsync(admin, $"/admin/orders/{number}"))
        {
            var page = await full.GetInertiaPageAsync();
            foreach (
                var prop in new[]
                {
                    "order",
                    "events",
                    "delivery",
                    "customer",
                    "payments",
                    "plan",
                    "activeRiders",
                }
            )
                Assert.True(page.HasProp(prop), prop);
            Assert.Equal(number, page.Prop("order.number")?.ToString());
        }

        using var partial = await app.InertiaPartialAsync(
            admin,
            $"/admin/orders/{number}",
            "admin/Order",
            "order"
        );
        var reload = await partial.GetInertiaPageAsync();
        Assert.True(reload.HasProp("order"));
        Assert.False(reload.HasProp("events"));
        Assert.False(reload.HasProp("payments"));

        using var missing = await app.InertiaGetAsync(admin, "/admin/orders/TL-DOES-NOT-EXIST");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Delivery_board_pages_history_and_reloads_each_prop_alone()
    {
        var (admin, _) = await app.AdminAsync("lazy-deliveries@example.test");

        using (var full = await app.InertiaGetAsync(admin, "/admin/deliveries"))
        {
            var page = await full.GetInertiaPageAsync();
            foreach (
                var prop in new[] { "deliveries", "delivered", "deliveredToday", "riders", "zones" }
            )
                Assert.True(page.HasProp(prop), prop);
            Assert.Equal("1", page.Prop("delivered.currentPage")?.ToString());
        }

        using var partial = await app.InertiaPartialAsync(
            admin,
            "/admin/deliveries",
            "admin/Deliveries",
            "deliveredToday"
        );
        var reload = await partial.GetInertiaPageAsync();
        Assert.True(reload.HasProp("deliveredToday"));
        Assert.False(reload.HasProp("riders"));
        Assert.False(reload.HasProp("deliveries"));
    }

    [Fact]
    public async Task Alerts_inbox_and_unread_count_are_independent_lazy_props()
    {
        var (customer, _) = await app.SignUpAsync("lazy-alerts@example.test");

        using var partial = await app.InertiaPartialAsync(
            customer,
            "/account/alerts",
            "account/Alerts",
            "unreadCount"
        );
        var reload = await partial.GetInertiaPageAsync();
        Assert.True(reload.HasProp("unreadCount"));
        Assert.False(reload.HasProp("alerts"));

        using var full = await app.InertiaGetAsync(customer, "/account/alerts");
        var page = await full.GetInertiaPageAsync();
        Assert.True(page.HasProp("alerts"));
        Assert.True(page.HasProp("unreadCount"));
    }

    [Fact]
    public async Task Care_desk_pages_the_open_queue()
    {
        var (admin, _) = await app.AdminAsync("lazy-care@example.test");
        foreach (
            var (tab, prop) in new[]
            {
                ("warranties", "warrantyClaims"),
                ("insurance", "insuranceClaims"),
                ("repairs", "repairs"),
            }
        )
        {
            using var response = await app.InertiaGetAsync(
                admin,
                $"/admin/care?tab={tab}&show=all"
            );
            var page = await response.GetInertiaPageAsync();
            Assert.Equal("1", page.Prop($"{prop}.currentPage")?.ToString());
            Assert.Equal("all", page.Prop("show")?.ToString());
        }
    }

    [Fact]
    public async Task Signed_in_account_pages_encrypt_history()
    {
        var (customer, _) = await app.SignUpAsync("lazy-history@example.test");
        using var account = await app.InertiaGetAsync(customer, "/account/alerts");
        Assert.Equal(
            "true",
            (await account.GetInertiaPageAsync()).Raw["encryptHistory"]?.ToString()
        );

        var guest = app.Client();
        using var storefront = await app.InertiaGetAsync(guest, "/products");
        Assert.NotEqual(
            "true",
            (await storefront.GetInertiaPageAsync()).Raw["encryptHistory"]?.ToString()
        );
    }
}
