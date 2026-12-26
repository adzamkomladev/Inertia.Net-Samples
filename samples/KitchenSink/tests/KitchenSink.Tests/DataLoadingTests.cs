using System.Net;
using Inertia.Net.Testing;

namespace KitchenSink.Tests;

[Collection("App")]
public sealed class DataLoadingTests(AppFactory app) : AppTest(app)
{
    [Fact]
    public async Task Partial_reloads_omit_unchanged_users_but_send_updated_stats()
    {
        var page = await PageAsync("/features/data-loading/partial-reloads");
        var (_, held) = await page.ReloadHeldAsync(Client, "users", "stats");
        await App.SeedContactAsync();
        var (wire, restored) = await held.ReloadHeldAsync(Client, "users", "stats");

        new AssertableInertia(wire).Missing("users").Where("stats.total", 1);
        new AssertableInertia(restored).Has("users", 3).Where("users.0.name", "Alice");
        await page.ReloadOnlyAsync(Client, "users", "stats");
    }

    [Fact]
    public async Task Merge_props_append_prepend_and_reset()
    {
        var page = await PageAsync("/features/data-loading/prop-merging");

        Assert.Contains("notifications", page.MergeProps);
        Assert.Contains("activities", page.PrependProps);
        Assert.Contains("contacts.id", page.MatchPropsOn);
        Assert.Single(page.Prop("contacts")!.AsArray());

        var partial = await page.ReloadOnlyAsync(Client, "contacts");
        Assert.Equal(2, partial.Prop("contacts")!.AsArray().Count);

        using var response = await Client.InertiaGetAsync(
            page.Url,
            AppFactory.Version,
            request =>
            {
                request.Headers.TryAddWithoutValidation(
                    "X-Inertia-Partial-Component",
                    page.Component
                );
                request.Headers.TryAddWithoutValidation("X-Inertia-Partial-Data", "contacts");
                request.Headers.TryAddWithoutValidation("X-Inertia-Reset", "contacts");
            }
        );
        var reset = await response.GetInertiaPageAsync();
        Assert.Single(reset.Prop("contacts")!.AsArray());
    }

    [Fact]
    public async Task Once_props_are_skipped_when_the_client_already_holds_them()
    {
        var page = await PageAsync("/features/data-loading/once-props/1");
        Assert.True(page.OnceProps.ContainsKey("staticData"));
        Assert.True(page.OnceProps.ContainsKey("expiringData"));
        Assert.True(page.OnceProps.ContainsKey("shared-once-key"));

        using var response = await Client.InertiaGetAsync(
            "/features/data-loading/once-props/2",
            AppFactory.Version,
            request =>
                request.Headers.TryAddWithoutValidation(
                    "X-Inertia-Except-Once-Props",
                    "staticData,freshData,expiringData,shared-once-key"
                )
        );
        var second = await response.GetInertiaPageAsync();

        Assert.False(second.HasProp("staticData"));
        Assert.False(second.HasProp("aliasedData"));
        Assert.True(second.HasProp("dynamicData"));
        Assert.True(second.OnceProps.ContainsKey("staticData"));
    }

    [Fact]
    public async Task Deferred_groups_and_rescued_props_keep_their_metadata()
    {
        var page = await PageAsync("/features/data-loading/deferred-props");
        new AssertableInertia(page)
            .HasDeferred("slowStats")
            .HasDeferred("heavy", "heavyData")
            .HasDeferred("flakyReport");

        var heavy = await page.LoadDeferredPropsAsync(Client, "heavy");
        Assert.True(heavy.HasProp("heavyData"));

        using var response = await Client.InertiaGetAsync(
            page.Url,
            AppFactory.Version,
            request =>
            {
                request.Headers.TryAddWithoutValidation(
                    "X-Inertia-Partial-Component",
                    page.Component
                );
                request.Headers.TryAddWithoutValidation("X-Inertia-Partial-Data", "flakyReport");
            }
        );
        var flaky = await response.GetInertiaPageAsync();
        Assert.Contains("flakyReport", flaky.RescuedProps);
        Assert.False(flaky.HasProp("flakyReport"));
    }

    [Fact]
    public async Task Optional_props_are_only_resolved_when_requested()
    {
        var page = await PageAsync("/features/data-loading/when-visible");
        Assert.False(page.HasProp("section1"));
        Assert.False(page.HasProp("section2"));

        var loaded = await page.ReloadOnlyAsync(Client, "section1", "section2");
        Assert.True(loaded.HasProp("section1"));
        Assert.True(loaded.HasProp("section2"));
    }

    [Fact]
    public async Task Timeouts_rescue_the_slow_loader_and_keep_parallel_results()
    {
        var page = await PageAsync("/features/data-loading/timeouts");
        new AssertableInertia(page)
            .HasDeferred("fast")
            .HasDeferred("timeouts", "withinLimit")
            .HasDeferred("timeouts", "tooSlow")
            .HasDeferred("parallel", "parallelA")
            .HasDeferred("parallel", "parallelB");

        var loaded = await page.LoadDeferredPropsAsync(Client);
        Assert.True(loaded.HasProp("fast"));
        Assert.True(loaded.HasProp("withinLimit"));
        Assert.True(loaded.HasProp("parallelA"));
        Assert.True(loaded.HasProp("parallelB"));
        Assert.Contains("tooSlow", loaded.RescuedProps);
        Assert.False(loaded.HasProp("tooSlow"));
    }

    [Fact]
    public async Task Server_cache_reuses_the_value_until_it_is_invalidated()
    {
        // Start from a clean cache entry; the app's cache is shared by the whole fixture.
        using (
            var reset = await PostAsync("/features/data-loading/server-cache/invalidate", new { })
        )
        {
            Assert.Equal(HttpStatusCode.Redirect, reset.StatusCode);
        }

        var page = await PageAsync("/features/data-loading/server-cache");
        var first = page.Prop("cached.resolution")!.GetValue<int>();

        var cached = await page.ReloadOnlyAsync(Client, "cached");
        Assert.Equal(first, cached.Prop("cached.resolution")!.GetValue<int>());

        using (
            var invalidated = await PostAsync(
                "/features/data-loading/server-cache/invalidate",
                new { }
            )
        )
        {
            Assert.Equal(HttpStatusCode.Redirect, invalidated.StatusCode);
        }

        var after = await PageAsync("/features/data-loading/server-cache");
        Assert.NotEqual(first, after.Prop("cached.resolution")!.GetValue<int>());
    }
}
