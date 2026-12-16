using Inkwell.Data;
using Microsoft.EntityFrameworkCore;
using Runwick;

namespace Inkwell.Jobs;

[WorkflowName("comments.follow-up", Version = 1)]
public sealed record CommentFollowUp(Guid CommentId, Guid NoticeId) : IWorkflow<string>;

public sealed class CommentFollowUpHandler(AppDb db) : IWorkflowHandler<CommentFollowUp, string>
{
    public async Task<string> RunAsync(
        CommentFollowUp input,
        IWorkflowContext wf,
        CancellationToken ct
    )
    {
        // Give the live inbox a chance to reach the author first.
        await wf.SleepAsync("reading-window", TimeSpan.FromMinutes(15));
        var unread = await wf.StepAsync(
            "still-unread",
            async step =>
                await db.Notifications.AnyAsync(
                    n =>
                        n.Id == input.NoticeId
                        && n.ReadAt == null
                        && db.Comments.Any(c =>
                            c.Id == input.CommentId
                            && c.PostId == n.PostId
                            && c.Post.AuthorId == n.UserId
                            && c.Post.ArchivedAt == null
                            && c.Post.IsPublished
                        ),
                    step.CancellationToken
                )
        );
        if (!unread)
            return "closed";
        await wf.RunJobAsync("email-author", new CommentNotification(input.CommentId));
        return "processed";
    }
}
