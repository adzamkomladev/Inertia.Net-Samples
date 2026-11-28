using System.Collections.Concurrent;
using Inertia.Net;
using Inkwell.Data;
using Inkwell.Features.Analytics;
using Inkwell.Features.Notifications;
using Inkwell.Jobs;
using Inkwell.Jobs.Handlers;
using Microsoft.EntityFrameworkCore;
using Runwick;

namespace Inkwell.Infrastructure;

public sealed record PostCounters(
    Guid Id,
    long Sequence,
    int LikeCount,
    int CommentCount,
    int ViewCount,
    int RepostCount
);

/// <summary>The public feed events that ride the same SSE stream as the per-user live props.</summary>
public static class PostEvents
{
    static readonly LiveChannel Posts = LiveChannel.Public("posts");

    public static LiveEvent Changed { get; } = new("PostChanged", Posts);
    public static LiveEvent Created { get; } = new("NewPost", Posts);
    public static LiveEvent Removed { get; } = new("PostRemoved", Posts);
}

/// <summary>Queues realtime fan-out after the change has committed; delivery runs on the Runwick "events" queue.</summary>
public sealed class RealtimeEvents(IJobOutbox jobs)
{
    public async Task ChangedAsync(
        Guid postId,
        Guid? actor = null,
        string? notification = null,
        bool published = false
    ) => await jobs.DispatchAsync(new PostChanged(postId, actor, notification, published));

    public async Task RemovedAsync(Guid postId, Guid owner, bool wasPublic) =>
        await jobs.DispatchAsync(new PostRemoved(postId, owner, wasPublic));
}

public sealed class RealtimeDelivery(
    IJobOutbox jobs,
    IServiceScopeFactory scopes,
    IInertiaLive live,
    ILogger<RealtimeDelivery> logger
)
{
    // ponytail: process-local transient delivery; add a backplane and durable inbox for multiple instances/offline notifications.
    // ponytail: serialize snapshots globally; use per-post gates if event throughput becomes a bottleneck.
    readonly SemaphoreSlim gate = new(1, 1);
    long sequence;

    /// <summary>At most one analytics reload per owner per window: the first event of a burst is sent at once,
    /// the rest fold into one trailing <see cref="AnalyticsReload"/> job (playbook: throttle "something changed,
    /// reload" broadcasts). A scheduled trailing job marks the window closed; if it never runs (its instance went
    /// away) the mark expires so the next burst schedules a fresh one. Process-local like the delivery itself.</summary>
    static readonly ConcurrentDictionary<Guid, long> LastAnalyticsSend = new();
    static readonly ConcurrentDictionary<Guid, long> TrailingScheduled = new();
    static readonly TimeSpan AnalyticsWindow = TimeSpan.FromSeconds(1);
    static readonly TimeSpan TrailingStale = TimeSpan.FromSeconds(10);

    public async Task ChangedAsync(
        Guid postId,
        Guid? actor = null,
        string? notification = null,
        bool published = false
    )
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct = timeout.Token;
        var entered = false;
        try
        {
            await gate.WaitAsync(ct);
            entered = true;
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDb>();
            var post = await db
                .Posts.IgnoreQueryFilters()
                .AsNoTracking()
                .SingleOrDefaultAsync(p => p.Id == postId, ct);
            if (post is null)
                return;
            var owner = post.AuthorId;
            if (post.ArchivedAt is null && post.IsPublished)
            {
                var counters = new PostCounters(
                    postId,
                    ++sequence,
                    post.LikeCount,
                    post.CommentCount,
                    post.ViewCount,
                    post.RepostCount
                );
                await live.PublishAsync(
                    PostEvents.Changed,
                    new { postCounters = counters },
                    cancellationToken: ct
                );
                if (published)
                    await live.PublishAsync(
                        PostEvents.Created,
                        new { newPostId = postId },
                        cancellationToken: ct
                    );
                if (notification is not null && actor != owner)
                {
                    // The values carry the toast wording; the same event refreshes the owner's badge and open inbox.
                    await live.PublishAsync(
                        NotificationEvents.Created(owner),
                        new
                        {
                            notification = new
                            {
                                message = notification,
                                href = $"/posts/{post.Id}",
                            },
                        },
                        cancellationToken: ct
                    );
                }
            }
            // The owner's open dashboards reload their cached analytics props; publish points evict first.
            await PublishAnalyticsAsync(owner, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Realtime delivery failed for post {PostId}", postId);
            throw;
        }
        finally
        {
            if (entered)
                gate.Release();
        }
    }

    public async Task RemovedAsync(Guid postId, Guid owner, bool wasPublic)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct = timeout.Token;
        var entered = false;
        try
        {
            await gate.WaitAsync(ct);
            entered = true;
            if (wasPublic)
                await live.PublishAsync(
                    PostEvents.Removed,
                    new { removedPostId = postId },
                    cancellationToken: ct
                );
            // A removal invalidates the dashboards too; the delete path removed the cache entries just before enqueuing.
            await PublishAnalyticsTrailingAsync(owner, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Realtime removal delivery failed for post {PostId}", postId);
            throw;
        }
        finally
        {
            if (entered)
                gate.Release();
        }
    }

    /// <summary>Publishes the owner's analytics reload now when the window has passed, otherwise schedules one trailing publish.</summary>
    public async Task PublishAnalyticsAsync(Guid owner, CancellationToken ct)
    {
        var now = Environment.TickCount64;
        if (
            !LastAnalyticsSend.TryGetValue(owner, out var last)
            || now - last >= AnalyticsWindow.Ticks
        )
        {
            await PublishAnalyticsTrailingAsync(owner, ct);
            return;
        }
        // Inside the window: one trailing publish covers the whole burst. UniqueWhileActive folds dispatches while
        // the job is queued (a refusal keeps the mark); any other dispatch failure forgets it so the next event retries.
        if (
            !TrailingScheduled.TryGetValue(owner, out var scheduled)
            || now - scheduled >= TrailingStale.Ticks
        )
        {
            TrailingScheduled[owner] = now;
            try
            {
                await jobs.DispatchAsync(new AnalyticsReload(owner), ct);
            }
            catch (UniquenessConflictException) { }
            catch (RunwickException)
            {
                TrailingScheduled.TryRemove(owner, out _);
            }
        }
    }

    /// <summary>Publishes now, records the time (so the next burst within the window folds into a trailing job) and
    /// marks any scheduled trailing delivered.</summary>
    public async Task PublishAnalyticsTrailingAsync(Guid owner, CancellationToken ct)
    {
        LastAnalyticsSend[owner] = Environment.TickCount64;
        TrailingScheduled.TryRemove(owner, out _);
        await live.PublishAsync(AnalyticsEvents.Changed(owner), cancellationToken: ct);
    }
}
