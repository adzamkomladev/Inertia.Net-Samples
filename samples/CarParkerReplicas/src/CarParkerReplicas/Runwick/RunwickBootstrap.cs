using Runwick;

namespace CarParker.Infrastructure.Setup;

public static class RunwickBootstrap
{
    /// <summary>Prepares Runwick's Redis store (run by --initialize before the replicas start) and raises the scheduler capability.</summary>
    public static async Task PrepareAsync(
        IConfiguration config,
        ILogger logger,
        CancellationToken ct = default
    )
    {
        if (!RunwickSetup.IsEnabled(config))
            return;

        var connectionString = RunwickSetup.ConnectionString(config);
        var options = new RedisOptions { Persistence = RunwickSetup.Persistence(config) };
        var migration = await RunwickRedisMigrations.MigrateAsync(connectionString, options, ct);
        logger.LogInformation("Runwick Redis store ready: {Migration}", migration);

        if (!config.GetValue("Cron:Enabled", true))
            return;

        // Redis registers an application on its first start, and the scheduler capability can only be raised after that
        // (the PostgreSQL store let us insert the row directly). A throwaway host does the registration, then stops.
        var registration = Host.CreateApplicationBuilder();
        registration.Logging.ClearProviders();
        registration.Services.AddRunwick(r =>
            r.Application(RunwickSetup.Application(config)).UseRedis(connectionString, o => o.Persistence = options.Persistence)
        );
        using (var host = registration.Build())
        {
            await host.StartAsync(ct);
            await host.StopAsync(ct);
        }

        var changes = await RunwickRedisMigrations.ActivateCapabilityAsync(
            connectionString,
            RunwickSetup.Application(config),
            "scheduler",
            "carparker-replicas-startup",
            options,
            ct
        );
        if (changes.Any(c => c.Changed))
            logger.LogInformation(
                "Raised Runwick scheduler capability for {Application}",
                RunwickSetup.Application(config)
            );
    }
}
