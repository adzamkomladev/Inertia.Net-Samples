using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using TechLandier.Data;
using TechLandier.Features;

namespace TechLandier.Tests;

/// Boots the real app against a throwaway PostgreSQL database, without SSR.
public class AppFactory : WebApplicationFactory<Program>
{
    // One migrated template per test run: each fixture clones it instead of applying every migration again.
    const string TemplateDatabase = "techlandier_test_template";
    static readonly Lazy<string> Template = new(
        CreateTemplate,
        LazyThreadSafetyMode.ExecutionAndPublication
    );

    readonly string _dataDir = Path.Combine(
        Path.GetTempPath(),
        "vis-tests-" + Guid.NewGuid().ToString("N")
    );
    readonly string _database = "techlandier_test_" + Guid.NewGuid().ToString("N");

    static string BaseConnection =>
        DatabaseConnection.Parse(
            Environment.GetEnvironmentVariable("INERTIA_TEST_CONNECTION")
                ?? "Host=localhost;Port=55432;Username=inertiablog;Password=local-dev-password"
        );

    public AppFactory()
    {
        var admin = new NpgsqlConnectionStringBuilder(BaseConnection)
        {
            Database = "postgres",
            Pooling = false,
        };
        using var connection = new NpgsqlConnection(admin.ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(
            $"CREATE DATABASE \"{_database}\" TEMPLATE \"{Template.Value}\"",
            connection
        );
        command.ExecuteNonQuery();
    }

    static string CreateTemplate()
    {
        var admin = new NpgsqlConnectionStringBuilder(BaseConnection)
        {
            Database = "postgres",
            Pooling = false,
        };
        using (var connection = new NpgsqlConnection(admin.ConnectionString))
        {
            connection.Open();
            using var exists = new NpgsqlCommand(
                "SELECT 1 FROM pg_database WHERE datname = @name",
                connection
            );
            exists.Parameters.AddWithValue("name", TemplateDatabase);
            if (exists.ExecuteScalar() is null)
            {
                using var create = new NpgsqlCommand(
                    $"CREATE DATABASE \"{TemplateDatabase}\"",
                    connection
                );
                create.ExecuteNonQuery();
            }
        }

        var template = new NpgsqlConnectionStringBuilder(BaseConnection)
        {
            Database = TemplateDatabase,
            Pooling = false,
        };
        var options = new DbContextOptionsBuilder<AppDb>()
            .UseNpgsql(template.ConnectionString)
            .Options;
        using (var db = new AppDb(options))
        {
            db.Database.Migrate();
        }
        return TemplateDatabase;
    }

    string Connection =>
        new NpgsqlConnectionStringBuilder(BaseConnection) { Database = _database }.ConnectionString;

    /// <summary>The throwaway database's connection string (Runwick lifecycle assertions).</summary>
    public string ConnectionString => Connection;

    /// <summary>Runwick jobs with this name, optionally only the finished ones.</summary>
    public async Task<long> RunwickJobsAsync(
        string jobName,
        bool succeededOnly = false,
        Guid? orderId = null
    )
    {
        await using var connection = new NpgsqlConnection(Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM runwick.jobs j
            LEFT JOIN runwick.job_payloads p USING (application, job_id)
            WHERE job_name = @name AND (NOT @done OR state = 'succeeded')
            AND (@order = '' OR convert_from(p.payload_utf8, 'UTF8')::jsonb ->> 'orderId' = @order)
            """,
            connection
        );
        command.Parameters.AddWithValue("name", jobName);
        command.Parameters.AddWithValue("done", succeededOnly);
        command.Parameters.AddWithValue("order", orderId?.ToString() ?? "");
        return (long)(await command.ExecuteScalarAsync())!;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Cron:Enabled", "false");
        builder.UseSetting("DATABASE_URL", Connection);
        builder.UseSetting("App:DataDir", _dataDir);
        builder.UseSetting("App:BaseUrl", "http://localhost");
        // Build public gallery URLs without relying on local S3 credentials.
        builder.UseSetting("S3_PUBLIC_URL", "http://localhost/uploads");
        builder.UseSetting("Inertia:Ssr", "false");
        builder.UseSetting("Inertia:StartDevServer", "false");
        builder.UseSetting("EMAIL_API_KEY", "");
        builder.UseSetting("APP_NAME", "Plain Name"); // plain env-style name, see Plain_env_names_override_config_keys
        // A developer .env may point telemetry at SigNoz; test traffic must stay out of it.
        builder.UseSetting("Telemetry:Enabled", "false");
        // Windows EventLog is disposed before Runwick's hosted service finishes shutting down, and a
        // shutdown warning then fails the test-class cleanup. Console keeps the diagnostics.
        builder.ConfigureLogging(logging => logging.ClearProviders().AddConsole());
    }

    /// Every test client declares text/html so plain GETs count as page loads for the antiforgery
    /// pipeline (1.4 middleware only issues the XSRF-TOKEN cookie on page loads).
    public HttpClient Client()
    {
        var recorder = new XsrfRecorder();
        var jar = new System.Net.CookieContainer();
        var client = CreateDefaultClient(new Redirects(), new Cookies(jar), recorder);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html");
        _xsrf.Add(client, recorder);
        _jars.Add(client, jar);
        // Page-load bootstrap: every fresh client must acquire the antiforgery token before its first POST.
        using var response = client.GetAsync("/products").GetAwaiter().GetResult();
        return recorder.Token is null
            ? throw new InvalidOperationException(
                "The antiforgery token was not issued on the storefront bootstrap."
            )
            : client;
    }

    // Each client keeps its own antiforgery token, and a token only validates for the identity it was issued to
    // (signing in replaces it), so the recorder follows every Set-Cookie the client sees.
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<HttpClient, XsrfRecorder> _xsrf =
        new();

    // Cookie jars per client: raw transports (the live-hub WebSocket) rebuild the header from this.
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        HttpClient,
        System.Net.CookieContainer
    > _jars = new();

    /// The cookies the client currently holds, as a raw Cookie header for non-HTTP transports.
    public string CookieHeader(HttpClient client) =>
        _jars.TryGetValue(client, out var jar)
            ? jar.GetCookieHeader(new Uri("http://localhost"))
            : throw new InvalidOperationException(
                "The client was not created through the factory."
            );

    /// Follows redirects like a browser: 301/302/303 become GETs, 307/308 repeat the request.
    sealed class Redirects : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            var response = await base.SendAsync(request, ct);
            for (
                var hops = 0;
                hops < 10
                    && response.Headers.Location is { } location
                    && (int)response.StatusCode is 301 or 302 or 303 or 307 or 308;
                hops++
            )
            {
                var keep = (int)response.StatusCode is 307 or 308;
                var next = new HttpRequestMessage(
                    keep ? request.Method : HttpMethod.Get,
                    new Uri(request.RequestUri!, location)
                );
                foreach (var header in request.Headers)
                    next.Headers.TryAddWithoutValidation(header.Key, header.Value);
                if (keep)
                    next.Content = request.Content;
                response.Dispose();
                response = await base.SendAsync(next, ct);
                request = next;
            }
            return response;
        }
    }

    sealed class Cookies : DelegatingHandler
    {
        readonly System.Net.CookieContainer jar;

        public Cookies(System.Net.CookieContainer jar) => this.jar = jar;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            var uri = request.RequestUri!;
            request.Headers.Remove("Cookie");
            if (jar.GetCookieHeader(uri) is { Length: > 0 } cookies)
                request.Headers.TryAddWithoutValidation("Cookie", cookies);
            var response = await base.SendAsync(request, ct);
            if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
                foreach (var cookie in setCookies)
                    jar.SetCookies(uri, cookie);
            return response;
        }
    }

    sealed class XsrfRecorder : DelegatingHandler
    {
        public string? Token { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            var response = await base.SendAsync(request, ct);
            if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
                foreach (var cookie in cookies.Where(c => c.StartsWith("XSRF-TOKEN=")))
                    Token = Uri.UnescapeDataString(
                        cookie["XSRF-TOKEN=".Length..cookie.IndexOf(';')]
                    );
            return response;
        }
    }

    string? _version;

    /// Asset version the server expects (hash of the built Vite manifest); a mismatch answers Inertia GETs with 409.
    public async Task<string> VersionAsync()
    {
        if (_version is not null)
            return _version;
        using var html = await Client().GetAsync("/products");
        if (!html.IsSuccessStatusCode)
            throw new InvalidOperationException(await html.Content.ReadAsStringAsync());
        var page = await Inertia.Net.Testing.InertiaPage.ParseAsync(html);
        return _version = page.Version ?? "";
    }

    public async Task<HttpResponseMessage> InertiaGetAsync(HttpClient client, string url) =>
        await Inertia.Net.Testing.InertiaClientExtensions.InertiaGetAsync(
            client,
            url,
            await VersionAsync()
        );

    /// <summary>
    /// Partial reload the way the Inertia client fetches deferred props right after the page renders
    /// (same X-Inertia-Partial headers, only the requested prop is resolved server-side).
    /// </summary>
    public async Task<HttpResponseMessage> InertiaPartialAsync(
        HttpClient client,
        string url,
        string component,
        string prop
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Inertia", "true");
        request.Headers.Add("X-Inertia-Version", await VersionAsync());
        request.Headers.Add("X-Inertia-Partial-Component", component);
        request.Headers.Add("X-Inertia-Partial-Data", prop);
        return await client.SendAsync(request);
    }

    /// Registers through the real endpoint (antiforgery included) and optionally marks the email verified.
    public async Task<(HttpClient Client, Guid UserId)> SignUpAsync(
        string email,
        bool verified = true
    )
    {
        var client = Client();
        using var response = await SendAsync(
            client,
            "/register",
            new
            {
                name = "Test User",
                email,
                password = "correct-horse-battery",
                passwordConfirmation = "correct-horse-battery",
            }
        );
        // Registration lands on Auth/VerifyEmail as a 200 Inertia render for fresh users (the earlier
        // versions answered a bare 303); assert on the outcome rather than the exact status shape.
        var bodyText = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.OK
                && (bodyText.Contains("Auth/VerifyEmail") || bodyText.Contains(email)),
            $"register expected the verify-email landing; got {(int)response.StatusCode}: {Trunc(bodyText)}"
        );

        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        var user = await db.Users.SingleAsync(u => u.Email == email);
        if (verified)
        {
            user.EmailVerifiedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        return (client, user.Id);
    }

    /// A verified user with the admin role claim (ValidatePrincipal refreshes the cookie's claims from the database).
    public async Task<(HttpClient Client, Guid UserId)> AdminAsync(string email)
    {
        var (client, userId) = await SignUpAsync(email);
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        await db
            .Users.Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, "admin"));
        return (client, userId);
    }

    public sealed record SeededProduct(
        Guid ProductId,
        Guid CategoryId,
        Guid ZoneId,
        Guid RiderId,
        decimal Price,
        int DiscountPercent,
        int Stock
    );

    /// Seeds an active product with its own category, a POD-enabled delivery zone and an active rider.
    public async Task<SeededProduct> SeedProductAsync(
        string name,
        decimal price = 199.99m,
        int discountPercent = 0,
        int stock = 10,
        int warrantyMonths = 0,
        bool insurable = false,
        decimal zoneFee = 4m
    )
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        var category = new Category
        {
            Slug = "cat-" + Guid.NewGuid().ToString("N"),
            Name = "Test Category",
            Icon = "Cpu",
        };
        var zone = new DeliveryZone
        {
            Name = "Test Zone",
            Fee = zoneFee,
            EtaText = "Same day if ordered by 2pm",
            AllowPayOnDelivery = true,
        };
        var rider = new Rider
        {
            Name = "Test Rider",
            Phone = "+233 24 000 0000",
            Service = RiderServices.InHouse,
        };
        var product = new Product
        {
            Slug = "product-" + Guid.NewGuid().ToString("N"),
            Name = name,
            Brand = "TestBrand",
            CategoryId = category.Id,
            Price = price,
            DiscountPercent = discountPercent,
            Stock = stock,
            WarrantyMonths = warrantyMonths,
            IsInsurable = insurable,
            Status = ProductStatuses.Active,
            Keywords = name,
        };
        db.AddRange(category, zone, rider, product);
        if (stock > 0)
            db.StockMovements.Add(
                new StockMovement
                {
                    ProductId = product.Id,
                    Delta = stock,
                    Reason = StockReasons.Restock,
                    Note = "Initial stock on create",
                }
            );
        await db.SaveChangesAsync();
        return new SeededProduct(
            product.Id,
            category.Id,
            zone.Id,
            rider.Id,
            price,
            discountPercent,
            stock
        );
    }

    /// Direct database access for tests. A write made here bypasses the app's own invalidation points (a promoted role, an edited name), so the
    /// in-process principal cache is dropped afterwards, as if the app had invalidated it.
    public async Task<T> QueryAsync<T>(Func<AppDb, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        var result = await query(scope.ServiceProvider.GetRequiredService<AppDb>());
        (
            scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>()
            as Microsoft.Extensions.Caching.Memory.MemoryCache
        )?.Clear();
        return result;
    }

    /// An Inertia form submission: JSON body + X-Inertia + the antiforgery header.
    public async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        string url,
        object body,
        HttpMethod? method = null,
        bool precognition = false
    )
    {
        var token = await XsrfTokenAsync(client);
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body),
        };
        if (precognition)
            request.Headers.Add("Precognition", "true");
        request.Headers.Add("X-Inertia", "true");
        request.Headers.Add("X-Inertia-Version", await VersionAsync());
        request.Headers.Add("X-XSRF-TOKEN", token);
        return await client.SendAsync(request);
    }

    /// Pre-fetch the antiforgery token so several clients can submit concurrently (racing checkouts).
    public async Task<string> XsrfAsync(HttpClient client) => await XsrfTokenAsync(client);

    /// An Inertia form submission with a pre-fetched antiforgery token.
    public async Task<HttpResponseMessage> SendWithTokenAsync(
        HttpClient client,
        string token,
        string url,
        object body,
        HttpMethod? method = null
    )
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("X-Inertia", "true");
        request.Headers.Add("X-XSRF-TOKEN", token);
        return await client.SendAsync(request);
    }

    /// UseInertiaAntiforgeryCookie() writes XSRF-TOKEN on Inertia GETs; the client's cookie container keeps the matching .vis.af cookie.
    async Task<string> XsrfTokenAsync(HttpClient client) =>
        await Task.FromResult(
            _xsrf.TryGetValue(client, out var recorder) && recorder.Token is { } token
                ? token
                : throw new InvalidOperationException("No antiforgery token captured.")
        );

    static string Trunc(string s) => s.Length > 300 ? s[..300] : s;

    bool _disposed;

    // xUnit calls DisposeAsync and then Dispose (which calls DisposeAsync again); a second host stop throws
    // ObjectDisposedException from Inertia.Net's SsrNodeProcess.StopAsync, so dispose exactly once.
    public override async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            await base.DisposeAsync();
        }
        catch (Exception ex)
            when (ex is ObjectDisposedException
                || (
                    ex is AggregateException aggregate
                    && aggregate.Flatten().InnerExceptions.All(e => e is ObjectDisposedException)
                )
            )
        {
            // Runwick 0.1.0 can stop its worker after the host has already disposed the worker's CTS.
            // The host is gone either way; dropping the database below is the part cleanup still needs.
        }
        // Do not ClearAllPools(): xUnit disposes test classes in parallel, and a global clear would break the
        // other classes' live connections. The host has stopped; WITH (FORCE) below closes anything left.
        var admin = new NpgsqlConnectionStringBuilder(Connection) { Database = "postgres" };
        using (var connection = new NpgsqlConnection(admin.ConnectionString))
        {
            connection.Open();
            using var command = new NpgsqlCommand(
                $"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)",
                connection
            );
            command.ExecuteNonQuery();
        }
        try
        {
            Directory.Delete(_dataDir, recursive: true);
        }
        catch (IOException) { }
    }
}
