using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Themes.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Themes.DataAccess;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.WorkspacesAndDefinitions.Themes.Business;

public interface IInstallationThemes
{
    Task<PublishedTheme> ReadAsync(CancellationToken ct);
    Task<PublishedTheme> PublishAsync(PublishedTheme request, CancellationToken ct);
}

internal sealed class InstallationThemes(IInstallationThemeStore store, IWorkspaceAccess access) : IInstallationThemes
{
    public async Task<PublishedTheme> ReadAsync(CancellationToken ct)
    {
        var row = await store.ReadAsync(ct);
        return new(row.Revision, JsonSerializer.Deserialize<ThemePalette>(row.Palette, JsonSerializerOptions.Web)!);
    }

    public async Task<PublishedTheme> PublishAsync(PublishedTheme request, CancellationToken ct)
    {
        var json = access.CanManageTheme
            ? SerializePalette(request.Palette)
            : throw new WorkspaceProblemException(403, "forbidden", "The installation theme manager role is required.");
        if (!await store.TryPublishAsync(request.Revision, json, ct))
            throw new WorkspaceProblemException(409, "theme_changed", "The installation theme has changed.");
        return request with { Revision = request.Revision + 1 };
    }

    private static string SerializePalette(ThemePalette? palette)
    {
        if (palette is null || palette.InvalidTokens().Any())
            throw new WorkspaceProblemException(422, "invalid_theme", "The theme contains an unsupported token or value.");
        return JsonSerializer.Serialize(palette, JsonSerializerOptions.Web);
    }
}
