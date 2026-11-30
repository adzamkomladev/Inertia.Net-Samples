namespace CarParker.Infrastructure;

/// <summary>
/// Inertia prop caching for read-mostly pages (the PostgreSQL samples get this from short-lived query caches; MongoDB pays a
/// round trip and a LINQ translation per query, so the hot pages cache the assembled result instead). Every entry is fresh for a
/// few seconds, served stale while one request refreshes it, and dropped at once by the writes that change it:
/// <list type="bullet">
/// <item><see cref="LotsTag"/>: lot cards, spot counts. Dropped with the analytics invalidation points (booking, payment, cancel, check-in/out, lot edits).</item>
/// <item><see cref="AdminTag"/>: the admin overview counters, dropped at the same points plus refund decisions.</item>
/// <item><see cref="UserTag"/>: one customer's account and bookings pages, dropped when that customer books, pays or cancels.</item>
/// </list>
/// Claims, incidents and other counters the overview reads are covered by the short fresh window, not by tags.
/// </summary>
public static class PageCache
{
    public const string LotsTag = "page:lots";
    public const string AdminTag = "page:admin";

    public static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan StaleFor = TimeSpan.FromSeconds(20);

    /// <summary>The guard console and other operational boards: short windows, still dropped by activity.</summary>
    public static readonly TimeSpan LiveFreshFor = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan LiveStaleFor = TimeSpan.FromSeconds(10);

    public static string UserTag(Guid userId) => $"page:user:{userId}";

    /// <summary>Lot, spot or booking activity: public lot cards and the admin overview change.</summary>
    public static async Task PublicChangedAsync(IInertiaCache cache, CancellationToken ct)
    {
        await cache.RemoveByTagAsync(LotsTag, ct);
        await cache.RemoveByTagAsync(AdminTag, ct);
    }

    /// <summary>One customer's own booking, payment or cancellation: their account and bookings pages change.</summary>
    public static async Task UserChangedAsync(IInertiaCache cache, Guid userId, CancellationToken ct) =>
        await cache.RemoveByTagAsync(UserTag(userId), ct);
}

/// <summary>
/// One read feeding several cached props of the same page. The page's props are separate on the client, but they come from the same few
/// queries, so the first prop that misses runs the loader and the others in that request reuse its task. Create one per request.
/// The service is the one Inertia resolves for the loading prop, so a stale-while-revalidate refresh never touches a disposed request scope.
/// </summary>
public sealed class Shared<TService, TData>(Func<TService, CancellationToken, Task<TData>> load)
    where TService : notnull
{
    readonly object _gate = new();
    Task<TData>? _task;

    async Task<TData> GetAsync(TService service, CancellationToken ct)
    {
        Task<TData> task;
        lock (_gate)
            task = _task ??= load(service, ct);
        return await task;
    }

    public InertiaProp Part<T>(Func<TData, T> pick, string key, TimeSpan fresh, TimeSpan stale, params string[] tags)
    {
        async Task<T> Load(TService service, CancellationToken ct) => pick(await GetAsync(service, ct));
        return Inertia.Net.Inertia.Prop<TService, T>(Load).Cache(key, fresh, stale, tags);
    }
}
