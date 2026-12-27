using System.Security.Claims;
using Inkwell.Infrastructure;

namespace Inkwell.Features.Notifications;

public static class Notifications
{
    public static void MapNotifications(this IEndpointRouteBuilder app)
    {
        var pushAvailable = app.ServiceProvider.GetService<Inertia.Net.Pwa.PushOptions>() != null;
        var group = app.MapGroup("/notifications").RequireAuthorization();
        group
            .MapGet(
                "/",
                (NotificationsService svc, ClaimsPrincipal user) =>
                {
                    var uid = user.UserId()!.Value;
                    return Render(
                        "Notifications/Index",
                        new InertiaProps
                        {
                            ["pushAvailable"] = pushAvailable,
                            ["items"] = Prop(async ct => await svc.ListAsync(uid, ct))
                                .Live(NotificationEvents.Created(uid)),
                        }
                    );
                }
            )
            .WithName("notifications.index");
        group
            .MapPost(
                "/read-all",
                async (NotificationsService svc, ClaimsPrincipal user, CancellationToken ct) =>
                {
                    await svc.MarkAllReadAsync(user.UserId()!.Value, ct);
                    return Back();
                }
            )
            .WithName("notifications.read-all");
    }
}
