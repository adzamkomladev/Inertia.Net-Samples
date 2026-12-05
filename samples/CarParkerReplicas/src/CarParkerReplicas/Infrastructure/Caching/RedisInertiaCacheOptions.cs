using System.Globalization;

namespace CarParker.Infrastructure.Caching;

/// <summary>
/// Settings for the shared Inertia cache. <see cref="Prefix"/> already contains the sample namespace
/// and <c>Cache:Version</c>; the raw version is exposed separately for diagnostics.
/// </summary>
public sealed record RedisInertiaCacheOptions(
    string Prefix,
    string Version,
    long MaxEntryBytes,
    TimeSpan TagTtlPadding,
    TimeSpan FailureLogInterval,
    long MaxSsrEntries = 10_000
)
{
    public static RedisInertiaCacheOptions FromConfiguration(
        IConfiguration configuration,
        string sampleNamespace
    )
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var version = VersionFrom(configuration);
        var maxEntryBytes = configuration.GetValue<long?>("Cache:MaxEntryBytes") ?? 0;
        if (maxEntryBytes < 0)
            throw new InvalidOperationException(
                "Cache:MaxEntryBytes must be zero or a positive number of bytes."
            );
        var paddingSeconds = configuration.GetValue<int?>("Cache:TagTtlPaddingSeconds") ?? 60;
        if (paddingSeconds < 0)
            throw new InvalidOperationException(
                "Cache:TagTtlPaddingSeconds must be zero or positive."
            );
        var failureLogSeconds = configuration.GetValue<int?>("Cache:FailureLogSeconds") ?? 30;
        if (failureLogSeconds < 1)
            throw new InvalidOperationException(
                "Cache:FailureLogSeconds must be at least one second."
            );
        // Inertia.Net 1.12.1 caps SSR cache entries because the key includes the query string. This custom
        // store applies the same 10,000-entry default; set Cache:MaxSsrEntries to a positive cap.
        var maxSsrEntries = configuration.GetValue<long?>("Cache:MaxSsrEntries") ?? 10_000;
        if (maxSsrEntries < 1)
            throw new InvalidOperationException("Cache:MaxSsrEntries must be positive.");

        return new RedisInertiaCacheOptions(
            RedisCacheKeys.Prefix(sampleNamespace, version),
            version,
            maxEntryBytes,
            TimeSpan.FromSeconds(paddingSeconds),
            TimeSpan.FromSeconds(failureLogSeconds),
            maxSsrEntries
        );
    }

    /// <summary><c>Cache:Version</c> first, then <c>CACHE_VERSION</c>; <c>v1</c> when neither is set.</summary>
    public static string VersionFrom(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var value = configuration["Cache:Version"];
        if (string.IsNullOrWhiteSpace(value))
            value = configuration["CACHE_VERSION"];
        if (string.IsNullOrWhiteSpace(value))
            return "v1";
        var version = value.Trim();
        if (version.IndexOf(':') >= 0 || version.Any(char.IsWhiteSpace))
            throw new InvalidOperationException(
                "Cache:Version must not contain colons or whitespace."
            );
        return version;
    }

    public string Describe() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"prefix={Prefix}, maxEntryBytes={MaxEntryBytes}, maxSsrEntries={MaxSsrEntries}, tagTtlPadding={TagTtlPadding.TotalSeconds}s"
        );
}
