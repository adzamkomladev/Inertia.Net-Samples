using System.Text.Json;
using Inertia.Net.Pwa;
using Inkwell.Features.Notifications;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Inkwell.Infrastructure.Setup;

public static class PwaSetup
{
    const string SessionKey = "pwa-login";

    public static AuthenticationProperties? Ticket(HttpContext http) =>
        http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Properties;

    public static string? Partition(HttpContext http) => Ticket(http)?.GetString(SessionKey);

    // Keep the login generation in the protected ticket, through claim refresh and sliding renewal.
    public static void ConfigurePushSession(CookieAuthenticationOptions options)
    {
        var validate = options.Events.OnValidatePrincipal;
        options.Events.OnValidatePrincipal = async context =>
        {
            await validate(context);
            if (context.Principal != null && context.Properties.GetString(SessionKey) == null)
            {
                context.Properties.SetString(SessionKey, Guid.NewGuid().ToString("N"));
                context.ShouldRenew = true;
            }
        };
        options.Events.OnSigningIn = async context =>
        {
            if (context.Properties.GetString(SessionKey) == null)
            {
                await RevokeAsync(context.HttpContext);
                context.Properties.SetString(SessionKey, Guid.NewGuid().ToString("N"));
            }
        };
        options.Events.OnSigningOut = async context => await RevokeAsync(context.HttpContext);
    }

    static async Task RevokeAsync(HttpContext http)
    {
        if (Partition(http) is { } partition)
            await http
                .RequestServices.GetRequiredService<IPushSubscriptionStore>()
                .RevokeAsync(partition, null, null, http.RequestAborted);
    }

    public static void AddAppPwa(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration.GetSection("Push");
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<IPushSubscriptionStore, PushStore>();
        builder.Services.AddInertiaPwa(o =>
        {
            o.Name = "Inkwell";
            o.ThemeColor = "#faf8f3";
            o.CustomizeManifest = manifest =>
            {
                var root = manifest["scope"]!.GetValue<string>().TrimEnd('/');
                manifest["background_color"] = o.ThemeColor;
                manifest["description"] = "Read, save and publish essays.";
                manifest["shortcuts"] = JsonSerializer.SerializeToNode(
                    new[]
                    {
                        new { name = "Latest essays", url = root + "/posts" },
                        new { name = "Bookmarks", url = root + "/bookmarks" },
                        new { name = "Write an essay", url = root + "/posts/create" },
                        new { name = "Notifications", url = root + "/notifications" },
                        new { name = "Offline reading", url = root + "/pwa/offline.html" },
                    }
                );
            };
            o.EnableOffline();
            o.Partition = Partition;
            if (config.GetChildren().Any(setting => !string.IsNullOrWhiteSpace(setting.Value)))
                o.EnablePushNotifications(push =>
                {
                    push.Subject = config["Subject"];
                    push.PublicKey = config["PublicKey"];
                    push.PrivateKey = config["PrivateKey"];
                    push.KeyId = string.IsNullOrWhiteSpace(config["KeyId"])
                        ? "1"
                        : config["KeyId"]!;
                });
        });
    }
}
