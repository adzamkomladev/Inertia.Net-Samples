using CarParker.Data;
using CarParker.Features;
using Microsoft.AspNetCore.DataProtection;
using MongoDB.Driver;

namespace CarParker.Infrastructure.Setup;

public static class DataSetup
{
    public static WebApplicationBuilder AddBlogData(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        // Everything that must survive a redeploy lives here (Coolify persistent storage mounts /data).
        var contentRoot = builder.Environment.ContentRootPath;
        var sampleRoot = File.Exists(
            Path.Combine(contentRoot, "..", "..", "CarParkerReplicas.slnx")
        )
            ? Path.GetFullPath(Path.Combine(contentRoot, "..", ".."))
            : contentRoot;
        var dataDir = Path.GetFullPath(
            config["App:DataDir"] is { Length: > 0 } d ? d : "storage",
            sampleRoot
        );
        Directory.CreateDirectory(dataDir);
        var mongoUrl =
            config["DATABASE_URL"]
            ?? config.GetConnectionString("Default")
            ?? throw new InvalidOperationException("DATABASE_URL must be configured.");
        var mongoSettings = MongoClientSettings.FromConnectionString(mongoUrl);
        // Pool sizing follows MongoDB's connection-pool tuning guide: maxPoolSize in DATABASE_URL wins unless
        // Mongo:MaxConnectionPoolSize is set explicitly, and the default is 200 per process. Smaller pools fail instead of queueing: the wait queue is
        // 5x the pool, and a 100 pool answered 500 (MongoWaitQueueFullException) at 500+ VUs; 3 x 300 oversubscribed a small mongod.
        // MaxConnecting (driver default 2) caps concurrent connection establishment, so a burst ramps the pool instead of
        // storming mongod; MinConnectionPoolSize pre-warms it.
        mongoSettings.MaxConnectionPoolSize = config.GetValue(
            "Mongo:MaxConnectionPoolSize",
            mongoUrl.Contains("maxPoolSize=", StringComparison.OrdinalIgnoreCase)
                ? mongoSettings.MaxConnectionPoolSize
                : 200
        );
        mongoSettings.MinConnectionPoolSize = config.GetValue("Mongo:MinConnectionPoolSize", 10);
        mongoSettings.MaxConnecting = config.GetValue("Mongo:MaxConnecting", 4);
        builder.Services.AddSingleton<IMongoClient>(_ => new MongoClient(mongoSettings));
        builder.Services.AddSingleton<AppDb>();

        // The key ring follows Redis whenever Redis is configured, even in the one-shot --initialize
        // process where Replicas:Enabled=false. Otherwise auth/antiforgery/state cookies would be
        // encrypted with different keys by the initializer and the app replicas.
        if (ReplicaSetup.HasRedis(config))
            ReplicaSetup.AddSharedRedis(builder);
        else
            builder
                .Services.AddDataProtection()
                .SetApplicationName(ReplicaSetup.Namespace(builder))
                .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));
        return builder;
    }
}
