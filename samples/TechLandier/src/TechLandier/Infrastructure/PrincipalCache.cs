using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using TechLandier.Data;

namespace TechLandier.Infrastructure;

/// <summary>
/// Cookie validation reads the signed-in user (and avatar key) on every authenticated request, about 1.2 queries per request in the
/// profile. This keeps that lookup in process for <see cref="Ttl"/>. Writes that change a claim the cookie carries (verification, name,
/// avatar, theme, role) call <see cref="Invalidate"/> on the replica that handles them; the other replicas see the change within
/// <see cref="Ttl"/> at worst, which is also how long a removed admin keeps a role on a replica that did not process the removal.
/// Missing users are never cached, so a deleted account is rejected at once.
/// </summary>
public sealed class PrincipalCache(IMemoryCache cache)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(10);

    // Bumped by Invalidate: a load that started before an invalidation does not store its (possibly stale) result, so a revoked role
    // cannot be put back into the cache by a read that was already in flight.
    readonly ConcurrentDictionary<Guid, long> generations = new();

    static string Key(Guid userId) => $"principal:{userId}";

    public async Task<(User User, string? AvatarKey)?> GetAsync(
        Guid userId,
        Func<CancellationToken, Task<(User User, string? AvatarKey)?>> load,
        CancellationToken ct
    )
    {
        if (cache.TryGetValue(Key(userId), out (User User, string? AvatarKey) hit))
            return hit;
        var before = generations.GetValueOrDefault(userId);
        var account = await load(ct);
        if (account is { } value && generations.GetValueOrDefault(userId) == before)
            cache.Set(Key(userId), value, Ttl);
        return account;
    }

    public void Invalidate(Guid userId)
    {
        generations.AddOrUpdate(userId, 1, (_, g) => g + 1);
        cache.Remove(Key(userId));
    }
}
