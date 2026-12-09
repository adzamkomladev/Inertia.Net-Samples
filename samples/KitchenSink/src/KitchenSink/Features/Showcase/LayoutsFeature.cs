namespace KitchenSink.Features.Showcase;

public static class LayoutsFeature
{
    public static IEndpointRouteBuilder MapLayouts(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/features/layouts").RequireAuthorization();

        group.MapGet(
            "/persistent-layouts",
            () => Inertia.Net.Inertia.Render("Features/Layouts/PersistentLayouts")
        );
        group.MapGet(
            "/persistent-layouts/page-2",
            () => Inertia.Net.Inertia.Render("Features/Layouts/PersistentLayoutsPageTwo")
        );
        group.MapGet(
            "/nested-layouts",
            () => Inertia.Net.Inertia.Render("Features/Layouts/NestedLayouts")
        );
        group.MapGet(
            "/head",
            () =>
                Inertia
                    .Net.Inertia.Render("Features/Layouts/Head")
                    // Server-managed head tags travel as the `head` prop (serverHead: true in app.ts). The
                    // alternate links show Inertia.Net 1.10.4's per-language head keys; the page's own
                    // <Head> tags still win for the same head-key.
                    .WithHead(h =>
                        h.Title("Head Component")
                            .Meta("description", "Document head management with Inertia.js")
                            .Alternate("en", "/features/layouts/head")
                            .Alternate("x-default", "/features/layouts/head")
                    )
        );
        group.MapGet(
            "/layout-props",
            () => Inertia.Net.Inertia.Render("Features/Layouts/LayoutProps")
        );

        return endpoints;
    }
}
