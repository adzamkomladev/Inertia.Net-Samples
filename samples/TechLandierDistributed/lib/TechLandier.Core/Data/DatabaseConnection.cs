using Microsoft.AspNetCore.WebUtilities;
using Npgsql;

namespace TechLandier.Data;

public static class DatabaseConnection
{
    public static string Parse(string value)
    {
        if (
            !value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)
        )
            return ForPgDog(value);

        var uri = new Uri(value);
        if (string.IsNullOrEmpty(uri.Host) || uri.AbsolutePath.Length < 2)
            throw new ArgumentException("DATABASE_URL must include a host and database name.");

        var connection = new NpgsqlConnectionStringBuilder
        {
            Host = uri.IdnHost,
            Port = uri.Port < 0 ? 5432 : uri.Port,
            Database = Uri.UnescapeDataString(uri.AbsolutePath[1..]),
        };

        if (uri.UserInfo.Length > 0)
        {
            var credentials = uri.UserInfo.Split(':', 2);
            connection.Username = Uri.UnescapeDataString(credentials[0]);
            if (credentials.Length == 2)
                connection.Password = Uri.UnescapeDataString(credentials[1]);
        }

        foreach (var (key, option) in QueryHelpers.ParseQuery(uri.Query))
        {
            if (key.Equals("sslmode", StringComparison.OrdinalIgnoreCase))
                connection.SslMode = Enum.Parse<SslMode>(
                    option.ToString().Replace("-", ""),
                    ignoreCase: true
                );
            else
                connection[key] = option.ToString();
        }

        // Pool size is deployable per environment without rewriting the URL. It must stay below
        // PostgreSQL max_connections together with the Runwick and health-check connections.
        var poolSize = Environment.GetEnvironmentVariable("DATABASE_POOL_SIZE");
        if (int.TryParse(poolSize, out var parsedPoolSize) && parsedPoolSize > 0)
            connection.MaxPoolSize = parsedPoolSize;

        return ForPgDog(connection.ConnectionString);
    }

    /// <summary>
    /// A connection that routes through PgDog (its startup options carry <c>pgdog.</c>) is pooled by PgDog in transaction mode, which tracks
    /// session state itself, so Npgsql's reset on close (<c>DISCARD ALL</c>) is turned off unless the connection string sets it explicitly
    /// (Npgsql Compatibility Notes, "Manage client pooling"). The client-side pool stays on and small (<c>Maximum Pool Size</c> comes from
    /// the connection string): it keeps connection churn off PgDog, whose accept and SCRAM work is what saturates when every call opens a
    /// new connection. Waiting beyond that happens at PgDog (<c>default_pool_size</c>, <c>checkout_timeout</c>).
    /// </summary>
    static string ForPgDog(string connectionString)
    {
        if (
            !connectionString.Contains("pgdog.", StringComparison.OrdinalIgnoreCase)
            || connectionString.Contains("No Reset On Close", StringComparison.OrdinalIgnoreCase)
            || connectionString.Contains("NoResetOnClose", StringComparison.OrdinalIgnoreCase)
        )
            return connectionString;
        return new NpgsqlConnectionStringBuilder(connectionString) { NoResetOnClose = true }.ConnectionString;
    }
}
