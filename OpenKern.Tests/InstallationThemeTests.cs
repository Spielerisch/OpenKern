using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using OpenKern.Client.Components.WorkspacesAndDefinitions.Themes.DataAccess;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Themes.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task PublishedThemeIsSharedAndOnlyTheInstallationRoleCanReplaceItsCurrentRevision()
    {
        const string url = "/api/installation/theme";
        await using var host = fixture.OpenHost(false);
        using var visitor = host.CreateClient();
        using var admin = host.As("workspace-admin", "issue-admins", "workspace-creators");
        using var manager = host.As("designer", "theme-managers");
        await Error(await visitor.GetAsync(url), HttpStatusCode.Unauthorized);
        var current = (await manager.GetFromJsonAsync<PublishedTheme>(url))!;
        var palette = ThemeImport.Read("""
            :root { --primary: oklch(0.55 0.19 278); --radius: 0.75rem; }
            .dark { --primary: 265 90% 80%; --border: oklch(1 0 0 / 12%); }
            @theme inline { --color-primary: var(--primary); }
            """);
        var update = new PublishedTheme(current.Revision, palette);
        await Error(await visitor.PutAsJsonAsync(url, update), HttpStatusCode.Unauthorized);
        await Error(await admin.PutAsJsonAsync(url, update), HttpStatusCode.Forbidden);
        Assert.False((await admin.GetFromJsonAsync<WorkspaceCatalog>("/api/workspaces"))!.CanManageTheme);
        Assert.True((await manager.GetFromJsonAsync<WorkspaceCatalog>("/api/workspaces"))!.CanManageTheme);
        using var success = await manager.PutAsJsonAsync(url, update);
        success.EnsureSuccessStatusCode();
        await Error(await manager.PutAsJsonAsync(url, update), HttpStatusCode.Conflict);
        var saved = (await manager.GetFromJsonAsync<PublishedTheme>(url))!;
        Assert.Equal(current.Revision + 1, saved.Revision);
        Assert.Equal("hsl(265 90% 80%)", saved.Palette.Dark["primary"]);
        Assert.Equal("0.75rem", saved.Palette.Dark["radius"]);
        Assert.Equal("oklch(1 0 0 / 12%)", saved.Palette.Dark["border"]);
        saved.Palette.Light["primary"] = "url(example.com)";
        await Error(await manager.PutAsJsonAsync(url, saved), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(saved.Revision, (await manager.GetFromJsonAsync<PublishedTheme>(url))!.Revision);

        var definition = Example("issue-tracker");
        definition["appearance"] ??= new JsonObject();
        definition["appearance"]!["theme"] = JsonNode.Parse("""{"dark":{"primary":"#debdff"}}""");
        var workspace = await Activate(host, definition);
        var entry = (await admin.GetFromJsonAsync<WorkspaceCatalog>("/api/workspaces"))!.Workspaces.Single(w => w.WorkspaceId == workspace);
        var publicPalette = await visitor.GetFromJsonAsync<ThemePalette>("/assets/openkern-theme.json");
        Assert.Equal("hsl(265 90% 80%)", publicPalette!.Dark["primary"]);
        Assert.Equal("#debdff", entry.Theme!.Dark["primary"]);
        Assert.Empty(entry.Theme.Light);
        Assert.DoesNotContain((await manager.GetFromJsonAsync<WorkspaceCatalog>("/api/workspaces"))!.Workspaces, w => w.WorkspaceId == workspace);
    }
}

public sealed class ThemeImportTests
{
    [Fact]
    public void ReadsRegistryThemeAndSkipsUnrelatedStyles()
    {
        var palette = ThemeImport.Read("""
            {"type":"registry:style","cssVars":{"theme":{"font-sans":"Inter, sans-serif"},"light":{"background":"#fafaff","sidebar-background":"#fff","spacing":"0.25rem"},"dark":{"background":"#101422"}}}
            """);
        Assert.Equal("Inter, sans-serif", palette.Dark["font-sans"]);
        Assert.Equal("#fff", palette.Light["sidebar"]);
        Assert.DoesNotContain("spacing", palette.Light.Keys);
        Assert.Equal("#101422", palette.Dark["background"]);
        Assert.Empty(palette.InvalidTokens());
    }

    [Theory]
    [InlineData(":root { --primary: var(--unsupported); }")]
    [InlineData(":root { --primary: url(https://example.test); }")]
    [InlineData("body { color: red; }")]
    public void UnsupportedOrEmptyImportsCannotReplaceADraft(string css) =>
        Assert.Throws<FormatException>(() => ThemeImport.Read(css));
}
