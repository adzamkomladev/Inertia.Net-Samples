using Inertia.Net;

namespace TechLandier.Infrastructure;

/// <summary>
/// One read feeding several cached props of the same page. The page's props are separate on the client, but they come from the same few
/// queries, so the first prop that misses runs the loader and the others in that request reuse its task. Create one per request.
/// The service is the one Inertia resolves for the loading prop, so a stale-while-revalidate refresh never touches a disposed request scope.
/// </summary>
public sealed class SharedProps<TService, TData>(Func<TService, CancellationToken, Task<TData>> load)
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
