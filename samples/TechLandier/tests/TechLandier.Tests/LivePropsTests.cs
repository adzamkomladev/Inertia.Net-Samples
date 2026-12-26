using System.Net;
using System.Text;
using System.Text.Json;
using Inertia.Net.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using TechLandier.Data;
using TechLandier.Infrastructure;

namespace TechLandier.Tests;

/// <summary>
/// Live props deliver on the channels their listeners declare: the notification bell on the owner's
/// per-user channel, admin dashboards on the admins channel, and order timelines on the public
/// per-order channel the tracking pages declare. Delivery crosses the PostgreSQL backplane.
/// </summary>
public sealed class LivePropsTests(AppFactory app) : IClassFixture<AppFactory>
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
    public async Task Notification_and_admin_props_declare_their_channels()
    {
        var (admin, adminId) = await app.AdminAsync("liveadmin@example.test");

        using var overview = await app.InertiaGetAsync(admin, "/admin");
        new AssertableInertia(await overview.GetInertiaPageAsync())
            .HasLive("notifications", $"private:users.{adminId}", "Notification")
            .HasLive("kpis", "private:admins", "AdminPulse")
            .HasLive("revenueSeries", "private:admins", "AdminPulse")
            .HasLive("attention", "private:admins", "AdminPulse");

        using var analytics = await app.InertiaGetAsync(admin, "/admin/analytics");
        new AssertableInertia(await analytics.GetInertiaPageAsync())
            .HasLive("series", "private:admins", "AdminPulse")
            .HasLive("topProducts", "private:admins", "AdminPulse")
            .HasLive("categoryShare", "private:admins", "AdminPulse");

        // The admin order board refreshes its listed page props too.
        using var orders = await app.InertiaGetAsync(admin, "/admin/orders");
        new AssertableInertia(await orders.GetInertiaPageAsync()).HasLive(
            "orders",
            "private:admins",
            "AdminPulse"
        );

        // The delivery board listens on the same channel.
        using var deliveries = await app.InertiaGetAsync(admin, "/admin/deliveries");
        new AssertableInertia(await deliveries.GetInertiaPageAsync())
            .HasLive("deliveries", "private:admins", "AdminPulse")
            .HasLive("riders", "private:admins", "AdminPulse")
            .HasLive("zones", "private:admins", "AdminPulse");

        // A distinct inbox (the handlers test owns livecustomer@example.test in the shared fixture).
        var (customer, customerId) = await app.SignUpAsync("livealerts@example.test");
        using var alerts = await app.InertiaGetAsync(customer, "/account/alerts");
        new AssertableInertia(await alerts.GetInertiaPageAsync()).HasLive(
            "alerts",
            $"private:users.{customerId}",
            "Notification"
        );
    }

    [Fact]
    public async Task Handlers_publish_to_the_channels_the_pages_listen_on()
    {
        var (admin, _) = await app.AdminAsync("livehandler@example.test");

        // The admins channel reaches a signed-in admin; a customer cannot join it.
        await using var adminStream = await SseConnection.Open(admin, [("private", "admins")]);
        var (customer, customerId) = await app.SignUpAsync("livecustomer@example.test");
        await using var customerStream = await SseConnection.Open(
            customer,
            [("private", "admins")],
            refused: true
        );
        // The customer stream uses their own signed-in session, as a browser page would.
        await using var customerInbox = await SseConnection.Open(
            customer,
            [("private", $"users.{customerId}")]
        );

        await using var scope = app.Services.CreateAsyncScope();
        var hub = scope.ServiceProvider.GetRequiredService<IHubContext<StoreHub>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        var live = scope.ServiceProvider.GetRequiredService<IInertiaLive>();
        var gate = scope.ServiceProvider.GetRequiredService<AdminPulseGate>();
        gate.Reset(); // parallel fixtures share the process's gate; this test drives its own pushes
        var handler = new RealtimePushHandler(hub, live, gate, db);

        await handler.HandleAsync(
            new RealtimePush(
                "OrderChanged",
                Json.Parse(
                    new
                    {
                        orderNumber = "TL-X",
                        status = "paid",
                        paymentStatus = "settle",
                    }
                ),
                "admins"
            ),
            CancellationToken.None
        );
        Assert.Contains("AdminPulse", await adminStream.ReadInertiaAsync("AdminPulse"));

        await handler.HandleAsync(
            new RealtimePush(
                "Notification",
                Json.Parse(
                    new
                    {
                        title = "Installment received",
                        body = "Part 1/3 paid.",
                        href = "/account/credit",
                    }
                ),
                UserId: customerId.ToString()
            ),
            CancellationToken.None
        );
        Assert.Contains("Notification", await customerInbox.ReadInertiaAsync("Notification"));

        // Guests may join the public per-order channel.
        var guest = app.Client();
        await using var guestStream = await SseConnection.Open(guest, [("public", "orders.TL-X")]);
        await handler.HandleAsync(
            new RealtimePush(
                "OrderTimelineUpdated",
                Json.Parse(new { orderNumber = "TL-X" }),
                UserId: customerId.ToString()
            ),
            CancellationToken.None
        );
        Assert.Contains(
            "OrderTimelineUpdated",
            await guestStream.ReadInertiaAsync("OrderTimelineUpdated")
        );
    }

    /// <summary>An EventSource-style reader over the app's real SSE endpoint.</summary>
    sealed class SseConnection : IAsyncDisposable
    {
        readonly HttpResponseMessage _response;
        readonly StreamReader _reader;
        readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(30));

        public IReadOnlyList<string> Refused { get; private set; } = [];

        private SseConnection(HttpResponseMessage response, StreamReader reader) =>
            (_response, _reader) = (response, reader);

        public static async Task<SseConnection> Open(
            HttpClient client,
            (string Type, string Name)[] channels,
            bool refused = false
        )
        {
            var query = string.Join(
                "&",
                channels.Select(c => $"channel={c.Type}:{Uri.EscapeDataString(c.Name)}")
            );
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/inertia-live?{query}");
            request.Headers.Add("Origin", "http://localhost");
            request.Headers.Accept.ParseAdd("text/event-stream");
            var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead
            );
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var connection = new SseConnection(
                response,
                new StreamReader(await response.Content.ReadAsStreamAsync())
            );
            var connected = await connection.ReadEventAsync("connected");
            using var json = JsonDocument.Parse(connected);
            connection.Refused = json
                .RootElement.GetProperty("refused")
                .EnumerateArray()
                .Select(x => x.GetString()!)
                .ToArray();
            foreach (var channel in channels)
            {
                var key = $"{channel.Type}:{channel.Name}";
                Assert.Equal(refused, connection.Refused.Contains(key));
            }
            return connection;
        }

        public async Task<string> ReadInertiaAsync(string target) =>
            await ReadEventAsync("inertia", target);

        async Task<string> ReadEventAsync(string eventName, string? target = null)
        {
            var data = new StringBuilder();
            var current = "";
            while (!_timeout.IsCancellationRequested)
            {
                var line = await _reader.ReadLineAsync(_timeout.Token);
                if (line is null)
                    throw new IOException("The SSE stream ended.");
                if (line.Length == 0)
                {
                    if (
                        current == eventName
                        && (
                            target is null
                            || data.ToString().Contains(target, StringComparison.Ordinal)
                        )
                    )
                        return data.ToString();
                    current = "";
                    data.Clear();
                    continue;
                }
                if (line.StartsWith("event:", StringComparison.Ordinal))
                    current = line[6..].Trim();
                else if (line.StartsWith("data:", StringComparison.Ordinal))
                    data.Append(line[5..].Trim());
            }
            throw new TimeoutException($"No SSE {eventName} event containing '{target}'.");
        }

        public async ValueTask DisposeAsync()
        {
            await _timeout.CancelAsync();
            _reader.Dispose();
            _response.Dispose();
            _timeout.Dispose();
        }
    }
}

/// <summary>Small helper the live tests use to mint the SignalR payloads.</summary>
file static class Json
{
    public static System.Text.Json.JsonElement Parse(object value) =>
        System.Text.Json.JsonSerializer.SerializeToElement(
            value,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
        );
}
