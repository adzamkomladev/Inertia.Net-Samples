using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Inertia.Net.Pwa;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TechLandier.Data;
using TechLandier.Features;
using TechLandier.Infrastructure;

namespace TechLandier.Tests;

public sealed class PwaTests
{
    static void PushSettings(IWebHostBuilder builder)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pair = key.ExportParameters(true);
        builder.UseSetting(
            "Push:PublicKey",
            Base64Url.EncodeToString([4, .. pair.Q.X!, .. pair.Q.Y!])
        );
        builder.UseSetting("Push:PrivateKey", Base64Url.EncodeToString(pair.D!));
        builder.UseSetting("Push:Subject", "mailto:test@example.org");
        builder.UseSetting("Jobs:Enabled", "false");
    }

    sealed class CaptureSender : IInboxPushSender
    {
        public List<Guid> Sent { get; } = [];

        public async Task<PushResult> SendAsync(
            PushBinding binding,
            Guid eventId,
            int unread,
            DateTimeOffset expires,
            CancellationToken ct
        )
        {
            Assert.True(unread > 0);
            Assert.True(expires > DateTimeOffset.UtcNow);
            Sent.Add(eventId);
            return await Task.FromResult(new PushResult(201));
        }
    }

    sealed class PushFactory : AppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            PushSettings(builder);
        }
    }

    [Fact]
    public async Task Public_manifest_and_text_download_exclude_private_content()
    {
        await using var app = new AppFactory();
        var product = await app.SeedProductAsync("Tablet", 100, 25);
        var client = app.Client();
        var path = $"/pwa/products/{product.ProductId}";
        Assert.Contains("$75.00 when saved", await client.GetStringAsync(path));
        await app.QueryAsync(async db =>
            await db
                .Products.Where(p => p.Id == product.ProductId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, ProductStatuses.Archived))
        );
        using var hidden = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var manifest = await client.GetAsync("/manifest.webmanifest");
        Assert.Equal("application/manifest+json", manifest.Content.Headers.ContentType?.MediaType);
        var json = await manifest.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("TechLandier", json.GetProperty("name").GetString());
        Assert.Equal("standalone", json.GetProperty("display").GetString());
        Assert.Contains(
            json.GetProperty("shortcuts").EnumerateArray(),
            s => s.GetProperty("url").GetString() == "/pwa/offline.html"
        );
    }

    [Fact]
    public async Task Push_is_bound_to_login_and_registration_and_rechecks_inbox_before_delivery()
    {
        await using var app = new PushFactory();
        using var anonymous = await app.Client().GetAsync("/pwa/session");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        var (client, uid) = await app.SignUpAsync("push@example.test");
        var session = await client.GetFromJsonAsync<JsonElement>("/pwa/session");
        var partition = session.GetProperty("partition").GetString()!;
        Assert.False(session.TryGetProperty("privateKey", out _));
        var installation = Guid.NewGuid();
        var url = $"/pwa/subscriptions/{installation}";
        var device = new PushDevice(
            "https://fcm.googleapis.com/fcm/send/testing",
            session.GetProperty("publicKey").GetString()!,
            Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)),
            "1"
        );

        async Task<HttpResponseMessage> Bind(bool csrf, bool enabled = true, string? login = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, url)
            {
                Content = JsonContent.Create(device with { Enabled = enabled }),
            };
            request.Headers.Add("X-Pwa-Partition", login ?? partition);
            if (csrf)
                request.Headers.Add(
                    session.GetProperty("header").GetString()!,
                    session.GetProperty("token").GetString()
                );
            return await client.SendAsync(request);
        }
        using var rejected = await Bind(false);
        Assert.Equal(419, (int)rejected.StatusCode);
        using var mismatch = await Bind(true, login: "different");
        Assert.Equal(HttpStatusCode.Forbidden, mismatch.StatusCode);
        using var bound = await Bind(true);
        var registration = (
            await bound.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>()
        )
            .GetProperty("registration")
            .GetGuid();
        using var again = await Bind(true);
        Assert.Equal(
            registration,
            (await again.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("registration")
                .GetGuid()
        );

        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDb>();
        var store = services.GetRequiredService<IPushSubscriptionStore>();
        Assert.DoesNotContain(
            device.Endpoint,
            (await db.PushInstallations.AsNoTracking().SingleAsync()).ProtectedDevice
        );
        Assert.Null(await store.FindAsync("stranger", installation, default));
        var sender = new CaptureSender();
        var handler = new InboxPushHandler(
            db,
            store,
            NullLogger<InboxPushHandler>.Instance,
            sender
        );
        Alert Add(string kind)
        {
            var alert = new Alert
            {
                UserId = uid,
                Title = "Private",
                Body = "Private",
                Kind = kind,
            };
            db.Alerts.Add(alert);
            return alert;
        }
        var notice = Add(AlertKinds.OrderStatus);
        var promo = Add(AlertKinds.Promo);
        Add(AlertKinds.Knowledge);
        await db.SaveInboxAsync(services.GetRequiredService<IJobOutbox>(), default);
        Assert.Equal(1, await app.RunwickJobsAsync("push.inbox"));
        await handler.HandleAsync(new InboxPush(promo.Id, registration), default);
        Assert.Empty(sender.Sent);
        var job = new InboxPush(notice.Id, registration);
        await handler.HandleAsync(job, default);
        Assert.Equal(notice.Id, Assert.Single(sender.Sent));
        notice.ReadAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await handler.HandleAsync(job, default);
        Assert.Single(sender.Sent);

        using var muted = await Bind(true, false);
        muted.EnsureSuccessStatusCode();
        await store.RevokeAsync(partition, installation, registration, default);
        var current = await store.FindAsync(partition, installation, default);
        Assert.NotNull(current);
        Assert.False(current.Device.Enabled);
        Assert.NotEqual(registration, current.Registration);
        notice.ReadAt = null;
        await db.SaveChangesAsync();
        await handler.HandleAsync(job, default);
        await handler.HandleAsync(job with { Registration = current.Registration }, default);
        Assert.Single(sender.Sent);
        using var resumed = await Bind(true);
        resumed.EnsureSuccessStatusCode();
        var active = await store.FindAsync(partition, installation, default);
        Assert.NotNull(active);
        Assert.True(active.Device.Enabled);
        Assert.NotEqual(current.Registration, active.Registration);
        await handler.HandleAsync(job, default);
        Assert.Single(sender.Sent);
        using var logout = await app.SendAsync(client, "/logout", new { });
        logout.EnsureSuccessStatusCode();
        Assert.False(await db.PushInstallations.AnyAsync());
        using var signedOut = await client.GetAsync("/pwa/session");
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
    }
}
