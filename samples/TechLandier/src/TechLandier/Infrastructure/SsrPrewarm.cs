namespace TechLandier.Infrastructure;

/// <summary>
/// App-relative URLs that opted into the SSR startup prewarm. Routes register themselves here, next to
/// their cache opt-in, instead of a blanket list in the Inertia setup.
/// </summary>
public sealed class SsrPrewarmRoutes
{
    readonly List<string> urls = [];

    public IReadOnlyList<string> Urls => urls;

    public void Add(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        if (
            url[0] != '/'
            || url.StartsWith("//", StringComparison.Ordinal)
            || url.Contains('#')
            || url.Contains('\\')
            || url.Any(char.IsControl)
        )
            throw new ArgumentException(
                $"A prewarm URL is an app-relative path with an optional query and no fragment: '{url}'.",
                nameof(url)
            );
        if (!urls.Contains(url, StringComparer.Ordinal))
            urls.Add(url);
    }
}
