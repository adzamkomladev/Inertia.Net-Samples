using Microsoft.Extensions.DependencyInjection;
using TechLandier.Infrastructure;

namespace TechLandier.Tests;

public sealed class SsrPrewarmTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public void Only_routes_that_opt_in_are_registered()
    {
        using var _ = app.CreateClient(); // builds the host and maps the routes

        var urls = app.Services.GetRequiredService<SsrPrewarmRoutes>().Urls;

        Assert.Equal(["/", "/products", "/deals", "/support/policy"], urls);
        Assert.DoesNotContain("/about", urls);
        Assert.DoesNotContain("/products/{slug}", urls);
    }

    [Theory]
    [InlineData("products")]
    [InlineData("//products")]
    [InlineData("/products#reviews")]
    [InlineData("/products\\reviews")]
    public void Registry_rejects_urls_that_are_not_app_relative_paths(string url)
    {
        var routes = new SsrPrewarmRoutes();

        Assert.Throws<ArgumentException>(() => routes.Add(url));
    }
}
