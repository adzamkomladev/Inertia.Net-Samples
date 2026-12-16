using KitchenSink.Data;
using KitchenSink.Features.Crm;
using KitchenSink.Features.Showcase;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Runwick;

namespace KitchenSink.Infrastructure.Setup;

public static class DataSetup
{
    public static WebApplicationBuilder AddKitchenSinkData(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        var contentRoot = builder.Environment.ContentRootPath;
        var sampleRoot = File.Exists(Path.Combine(contentRoot, "..", "..", "KitchenSink.slnx"))
            ? Path.GetFullPath(Path.Combine(contentRoot, "..", ".."))
            : contentRoot;
        var dataDir = Path.GetFullPath(
            config["App:DataDir"] is { Length: > 0 } d ? d : "App_Data",
            sampleRoot
        );
        Directory.CreateDirectory(dataDir);

        var databasePath = config["DATABASE_PATH"] ?? Path.Combine(dataDir, "kitchen-sink.db");
        databasePath = Path.GetFullPath(databasePath, sampleRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);

        builder.Services.AddPooledDbContextFactory<AppDb>(o =>
            o.UseSqlite($"Data Source={databasePath}")
        );
        builder.Services.AddScoped(sp =>
            sp.GetRequiredService<IDbContextFactory<AppDb>>().CreateDbContext()
        );
        builder.Services.AddScoped<CrmService>();
        builder.Services.AddRunwick(r =>
        {
            r.Application("kitchen-sink").UseSqlite($"Data Source={databasePath}");
            r.AddWorkflow<LiveTickBurst, LiveTickBurstService>();
            r.AddWorker(w => w.Pool("ticks", p => p.Queues("default").FixedConcurrency(1)));
        });

        builder
            .Services.AddDataProtection()
            .SetApplicationName("KitchenSink")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));

        return builder;
    }

    public static async Task InitializeKitchenSinkDataAsync(
        this WebApplication app,
        CancellationToken cancellationToken = default
    )
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        await DemoSeeder.EnsureSeededAsync(db, cancellationToken);
        await RunwickSqliteMigrations.MigrateAsync(
            db.Database.GetConnectionString()!,
            cancellationToken
        );
    }
}
