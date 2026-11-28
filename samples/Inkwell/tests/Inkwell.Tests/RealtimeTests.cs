using System.Net;
using System.Text;
using System.Text.Json;
using Inertia.Net.Testing;
using Inkwell.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Inkwell.Tests;

public sealed class RealtimeTests(BlogFactory app) : IClassFixture<BlogFactory>
{
    [Fact]
    public async Task Sse_stream_accepts_the_page_origin_and_refuses_other_origins()
    {
        var client = app.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                BaseAddress = new Uri("https://localhost"),
            }
        );

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "/inertia-live?channel=public:posts"
        );
        request.Headers.Add("Origin", "https://localhost");
        request.Headers.Accept.ParseAdd("text/event-stream");
        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        response.Dispose();

        using var deniedRequest = new HttpRequestMessage(
            HttpMethod.Get,
            "/inertia-live?channel=public:posts"
        );
        deniedRequest.Headers.Add("Origin", "https://another-site.example");
        deniedRequest.Headers.Accept.ParseAdd("text/event-stream");
        using var denied = await client.SendAsync(
            deniedRequest,
            HttpCompletionOption.ResponseHeadersRead
        );
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task Sse_delivers_public_feed_events_and_private_notifications()
    {
        var email = BlogFactory.NewEmail("realtime");
        var owner = await app.CreateUserAsync(email);
        var session = app.NewClient();
        await session.LoginOkAsync(email);

        var postId = await session.CreatePostAsync("Realtime post", "Persisted body");
        var cookie = await LoginCookieAsync(app, email);
        await using var stream = await SseConnection.Open(
            app,
            cookie,
            [("public", "posts"), ("private", $"users.{owner}")]
        );

        var realtime = app.Services.GetRequiredService<RealtimeEvents>();
        await realtime.ChangedAsync(
            postId,
            Guid.CreateVersion7(),
            "Someone liked your post",
            published: true
        );
        await DeliverQueuedAsync();

        var changed = await stream.ReadInertiaAsync("PostChanged");
        using (var frame = JsonDocument.Parse(changed))
        {
            // The SSE data is { channel, payload }, and the payload is the broadcast envelope.
            var payload = frame.RootElement.GetProperty("payload");
            var counters = payload
                .GetProperty("__inertia")
                .GetProperty("props")
                .GetProperty("postCounters");
            Assert.Equal(postId, counters.GetProperty("id").GetGuid());
            Assert.Equal(0, counters.GetProperty("likeCount").GetInt32());
            Assert.False(counters.TryGetProperty("authorId", out _));
        }

        Assert.Contains(postId.ToString(), await stream.ReadInertiaAsync("NewPost"));
        var notification = await stream.ReadInertiaAsync("Notification");
        Assert.Contains("Someone liked your post", notification);
        Assert.Contains($"/posts/{postId}", notification);
        // The owner's dashboards listen on the same private channel.
        Assert.Contains("AnalyticsChanged", await stream.ReadInertiaAsync("AnalyticsChanged"));

        await realtime.RemovedAsync(postId, owner, true);
        await DeliverQueuedAsync();
        Assert.Contains(postId.ToString(), await stream.ReadInertiaAsync("PostRemoved"));
    }

    [Fact]
    public async Task Live_props_declare_the_owner_channel_and_sse_refuses_foreign_channels()
    {
        var email = BlogFactory.NewEmail("liveprops");
        var owner = await app.CreateUserAsync(email);
        var session = app.NewClient();
        await session.LoginOkAsync(email);

        var page = await (await session.GetAsync("/analytics")).GetInertiaPageAsync();
        new AssertableInertia(page)
            .HasLive("notifications", $"private:users.{owner}", "Notification")
            .HasLive("summary", $"private:users.{owner}", "AnalyticsChanged")
            .HasLive("series", $"private:users.{owner}", "AnalyticsChanged")
            .HasLive("topPosts", $"private:users.{owner}", "AnalyticsChanged");

        var postId = await session.CreatePostAsync("Live dashboard", "body");
        var ownerStream = await SseConnection.Open(
            app,
            await LoginCookieAsync(app, email),
            [("private", $"users.{owner}")]
        );

        var strangerEmail = BlogFactory.NewEmail("livestranger");
        await app.CreateUserAsync(strangerEmail);
        var stranger = app.NewClient();
        await stranger.LoginOkAsync(strangerEmail);
        await using var strangerStream = await SseConnection.Open(
            app,
            await LoginCookieAsync(app, strangerEmail),
            [("private", $"users.{owner}")],
            refused: true
        );

        await app
            .Services.GetRequiredService<RealtimeEvents>()
            .ChangedAsync(postId, Guid.CreateVersion7(), "Someone liked your post");
        await DeliverQueuedAsync();
        await using (ownerStream)
        {
            Assert.Contains(
                "AnalyticsChanged",
                await ownerStream.ReadInertiaAsync("AnalyticsChanged")
            );
        }
        Assert.Contains($"private:users.{owner}", strangerStream.Refused);
    }

    async Task DeliverQueuedAsync() =>
        await app.DeliverJobsAsync("PostChanged", "PostRemoved", "AnalyticsReload");

    /// <summary>An EventSource-style reader over the app's real SSE endpoint.</summary>
    sealed class SseConnection : IAsyncDisposable
    {
        readonly HttpClient _client;
        readonly HttpResponseMessage _response;
        readonly StreamReader _reader;
        readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(30));

        public IReadOnlyList<string> Refused { get; private set; } = [];

        private SseConnection(
            HttpClient client,
            HttpResponseMessage response,
            StreamReader reader
        ) => (_client, _response, _reader) = (client, response, reader);

        public static async Task<SseConnection> Open(
            BlogFactory app,
            string cookieHeader,
            (string Type, string Name)[] channels,
            bool refused = false
        )
        {
            var client = app.CreateClient(
                new WebApplicationFactoryClientOptions
                {
                    AllowAutoRedirect = false,
                    BaseAddress = new Uri("https://localhost"),
                }
            );
            var query = string.Join(
                "&",
                channels.Select(c => $"channel={c.Type}:{Uri.EscapeDataString(c.Name)}")
            );
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/inertia-live?{query}");
            request.Headers.Add("Origin", "https://localhost");
            request.Headers.Accept.ParseAdd("text/event-stream");
            if (cookieHeader.Length > 0)
                request.Headers.Add("Cookie", cookieHeader);

            var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead
            );
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var connection = new SseConnection(
                client,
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
            _client.Dispose();
            _timeout.Dispose();
        }
    }

    /// <summary>The auth cookies of a fresh session, as a Cookie header for the stream request.</summary>
    static async Task<string> LoginCookieAsync(BlogFactory app, string email)
    {
        var client = app.NewClient();
        using var login = await client.PostAsync("/login", new { email, password = "Passw0rd!x" });
        Assert.True(
            login.Headers.Location?.OriginalString == "/posts"
                || (await login.GetInertiaPageAsync()) is { Url: "/posts" },
            $"Expected to land on /posts, got {login.StatusCode}"
        );
        var cookies = login.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];
        return string.Join("; ", cookies.Select(v => v.Split(';')[0]).Where(v => v.Contains('=')));
    }
}
