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
        var sampleRoot = File.Exists(Path.Combine(contentRoot, "..", "..", "CarParker.slnx"))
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
        // The driver default is 100 pooled connections and a blocking wait for a free one.
        // Keep enough headroom for the request fan-out, and treat the pool as a latency control
        // rather than a hard ceiling.
        mongoSettings.MaxConnectionPoolSize = config.GetValue("Mongo:MaxConnectionPoolSize", 300);
        mongoSettings.MinConnectionPoolSize = config.GetValue("Mongo:MinConnectionPoolSize", 10);
        builder.Services.AddSingleton<IMongoClient>(_ => new MongoClient(mongoSettings));
        builder.Services.AddSingleton<AppDb>();
        builder
            .Services.AddDataProtection()
            .SetApplicationName("CarParker")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));
        return builder;
    }
}
