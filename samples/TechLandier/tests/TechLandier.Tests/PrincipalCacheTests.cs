using Microsoft.Extensions.Caching.Memory;
using TechLandier.Data;
using TechLandier.Infrastructure;

namespace TechLandier.Tests;

public sealed class PrincipalCacheTests
{
    static (User, string?)? Account(Guid id, string name = "Ada") => (new User { Id = id, Name = name, Email = "a@example.test" }, null);

    [Fact]
    public async Task A_second_lookup_inside_the_ttl_does_not_load_again_and_invalidate_forces_a_reload()
    {
        var cache = new PrincipalCache(new MemoryCache(new MemoryCacheOptions()));
        var id = Guid.NewGuid();
        var loads = 0;
        async Task<(User User, string? AvatarKey)?> Load(CancellationToken _)
        {
            loads++;
            await Task.Yield();
            return Account(id, $"v{loads}");
        }

        Assert.Equal("v1", (await cache.GetAsync(id, Load, default))!.Value.User.Name);
        Assert.Equal("v1", (await cache.GetAsync(id, Load, default))!.Value.User.Name);
        Assert.Equal(1, loads);

        cache.Invalidate(id);
        Assert.Equal("v2", (await cache.GetAsync(id, Load, default))!.Value.User.Name);
        Assert.Equal(2, loads);
    }

    [Fact]
    public async Task A_missing_user_is_never_cached_so_a_deleted_account_is_rejected_at_once()
    {
        var cache = new PrincipalCache(new MemoryCache(new MemoryCacheOptions()));
        var id = Guid.NewGuid();
        var loads = 0;
        async Task<(User User, string? AvatarKey)?> Missing(CancellationToken _)
        {
            loads++;
            await Task.Yield();
            return null;
        }

        Assert.Null(await cache.GetAsync(id, Missing, default));
        Assert.Null(await cache.GetAsync(id, Missing, default));
        Assert.Equal(2, loads);
    }

    [Fact]
    public async Task A_load_that_was_in_flight_during_an_invalidation_does_not_put_stale_data_back()
    {
        var cache = new PrincipalCache(new MemoryCache(new MemoryCacheOptions()));
        var id = Guid.NewGuid();
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        async Task<(User User, string? AvatarKey)?> SlowStale(CancellationToken _)
        {
            started.SetResult();
            await release.Task;
            return Account(id, "stale-admin");
        }

        var inFlight = cache.GetAsync(id, SlowStale, default);
        await started.Task;
        cache.Invalidate(id); // e.g. the admin role was just removed
        release.SetResult();
        await inFlight;

        async Task<(User User, string? AvatarKey)?> Fresh(CancellationToken _)
        {
            await Task.Yield();
            return Account(id, "fresh");
        }
        var fresh = await cache.GetAsync(id, Fresh, default);
        Assert.Equal("fresh", fresh!.Value.User.Name);
    }
}
