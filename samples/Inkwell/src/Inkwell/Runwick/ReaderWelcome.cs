using Inertia.Net;
using Inkwell.Data;
using Inkwell.Features.Notifications;
using Microsoft.EntityFrameworkCore;
using Runwick;
using Runwick.Sqlite;

namespace Inkwell.Jobs;

[WorkflowName("reader.welcome", Version = 1)]
public sealed record ReaderWelcome(Guid UserId) : IWorkflow<int>;

public sealed class ReaderWelcomeHandler(IInertiaCache cache, IInertiaLive live, IJobOutbox jobs)
    : IWorkflowHandler<ReaderWelcome, int>
{
    public async Task<int> RunAsync(ReaderWelcome input, IWorkflowContext wf, CancellationToken ct)
    {
        var uid = input.UserId;
        var sent = 0;
        foreach (var topic in new[] { "feed", "bookmarks", "writing" })
        {
            if (topic != "feed")
                await wf.SleepAsync("reading-time", TimeSpan.FromDays(2));
            var created = await wf.StepInTransactionAsync(
                "suggest",
                async (tx, step) =>
                {
                    var token = step.CancellationToken;
                    await using var db = new AppDb(
                        new DbContextOptionsBuilder<AppDb>().UseSqlite(tx.Connection!).Options
                    );
                    await db.Database.UseTransactionAsync(tx, token);
                    if (!await db.Users.AnyAsync(u => u.Id == uid && u.EmailConfirmed, token))
                        return false;
                    if (
                        topic == "bookmarks"
                        && await db.Bookmarks.AnyAsync(b => b.UserId == uid, token)
                    )
                        return false;
                    if (
                        topic == "writing"
                        && await db.Posts.AnyAsync(p => p.AuthorId == uid, token)
                    )
                        return false;
                    var (title, href) = topic switch
                    {
                        "feed" => ("Welcome! Follow writers to shape your feed.", "/feed"),
                        "bookmarks" => ("Save an essay to revisit it in Bookmarks.", "/posts"),
                        _ => (
                            "Have something to share? Start with a private draft.",
                            "/posts/create"
                        ),
                    };
                    db.Notifications.Add(
                        new Notification
                        {
                            UserId = uid,
                            Title = title,
                            Href = href,
                        }
                    );
                    await db.SaveInboxAsync(jobs, token);
                    return true;
                }
            );
            if (!created)
                continue;
            sent++;
            await wf.StepAsync(
                "refresh-inbox",
                async step =>
                {
                    await NotificationsCache.InvalidateAsync(cache, uid, step.CancellationToken);
                    await live.PublishAsync(
                        NotificationEvents.Created(uid),
                        cancellationToken: step.CancellationToken
                    );
                }
            );
        }
        return sent;
    }
}
