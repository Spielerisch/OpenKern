using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.WorkspacesAndDefinitions.Themes.Business;
using OpenKern.Components.WorkspacesAndDefinitions.Themes.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.Themes.Controller;

[ApiController]
[Route("api/installation/theme")]
public sealed class InstallationThemeController(IInstallationThemes themes) : ControllerBase
{
    // The sign-in page consumes only public presentation tokens. Management metadata stays in the authenticated API.
    [HttpGet("/assets/openkern-theme.json"), AllowAnonymous, ApiExplorerSettings(IgnoreApi = true), ResponseCache(NoStore = true)]
    public async Task<ThemePalette> Styles(CancellationToken ct) => (await themes.ReadAsync(ct)).Palette;

    [HttpGet, Authorize]
    public Task<PublishedTheme> Read(CancellationToken ct) => themes.ReadAsync(ct);

    [HttpPut, Authorize, RequestSizeLimit(64 * 1024)]
    public Task<PublishedTheme> Publish(PublishedTheme request, CancellationToken ct) => themes.PublishAsync(request, ct);
}
