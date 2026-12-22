using System.Net.Http.Json;
using OpenKern.Components.WorkspacesAndDefinitions.Themes.Contracts;

namespace OpenKern.Client.Components.WorkspacesAndDefinitions.Themes.DataAccess;

internal sealed class InstallationThemeClient(HttpClient api)
{
    internal async Task<PublishedTheme> ReadAsync() =>
        await api.GetFromJsonAsync("installation/theme", ThemeJson.Default.PublishedTheme)
        ?? throw new HttpRequestException("Missing installation theme.");

    internal async Task<PublishedTheme> PublishAsync(PublishedTheme theme)
    {
        using var response = await api.PutAsJsonAsync("installation/theme", theme, ThemeJson.Default.PublishedTheme);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync(ThemeJson.Default.PublishedTheme))!;
    }
}
