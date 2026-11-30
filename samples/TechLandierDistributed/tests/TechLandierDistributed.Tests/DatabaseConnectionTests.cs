using Npgsql;
using TechLandier.Data;

namespace TechLandier.Tests;

public sealed class DatabaseConnectionTests
{
    [Fact]
    public void Database_url_decodes_credentials_and_ssl_options()
    {
        var parsed = new NpgsqlConnectionStringBuilder(
            DatabaseConnection.Parse(
                "postgresql://user:p%40ss%3Aword@localhost/sample%20db?sslmode=verify-full"
            )
        );
        Assert.Equal("localhost", parsed.Host);
        Assert.Equal(5432, parsed.Port);
        Assert.Equal("user", parsed.Username);
        Assert.Equal("p@ss:word", parsed.Password);
        Assert.Equal("sample db", parsed.Database);
        Assert.Equal(SslMode.VerifyFull, parsed.SslMode);
        Assert.Equal(
            55432,
            new NpgsqlConnectionStringBuilder(
                DatabaseConnection.Parse("postgres://localhost:55432/sample")
            ).Port
        );
        Assert.Equal(
            "Host=localhost;Database=sample",
            DatabaseConnection.Parse("Host=localhost;Database=sample")
        );
        Assert.Throws<ArgumentException>(() => DatabaseConnection.Parse("postgres://localhost/"));
    }

    [Fact]
    public void Connections_through_pgdog_skip_the_reset_on_close_and_keep_a_small_pool()
    {
        const string pgdog = "Host=pgdog;Port=6432;Database=app;Options=-c pgdog.role=primary;Maximum Pool Size=20";
        var parsed = new NpgsqlConnectionStringBuilder(DatabaseConnection.Parse(pgdog));
        Assert.True(parsed.NoResetOnClose);
        Assert.True(parsed.Pooling);
        Assert.Equal(20, parsed.MaxPoolSize);
        Assert.True(
            new NpgsqlConnectionStringBuilder(
                DatabaseConnection.Parse("postgres://u:p@pgdog:6432/app?Options=-c pgdog.role=replica")
            ).NoResetOnClose
        );
        // Explicit wins, and a direct connection (no pgdog option) is left exactly as written.
        Assert.False(
            new NpgsqlConnectionStringBuilder(DatabaseConnection.Parse(pgdog + ";No Reset On Close=false")).NoResetOnClose
        );
        Assert.Equal("Host=db;Database=app", DatabaseConnection.Parse("Host=db;Database=app"));
    }
}
