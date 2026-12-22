using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenKern.Components.QueriesAndExport.Search.Contracts;

namespace OpenKern.Client.Components.QueriesAndExport.Search.DataAccess;

internal sealed class WorkspaceSearchClient(HttpClient api)
{
    internal const int PageSize = 50;

    public async Task<SearchPage> FindAsync(Guid workspace, string text, string? type, string scope, int page,
        CancellationToken ct)
    {
        var offset = checked((page - 1) * PageSize);
        var path = $"workspaces/{workspace:D}/search?includeNumber=true&offset={offset}&limit={PageSize}" +
                   "&text=" + Uri.EscapeDataString(text) + "&scope=" + Uri.EscapeDataString(scope);
        if (!string.IsNullOrEmpty(type)) path += "&typeId=" + Uri.EscapeDataString(type);
        if (CultureInfo.CurrentUICulture.Name is { Length: > 0 } language)
            path += "&language=" + Uri.EscapeDataString(language);
        return await api.GetFromJsonAsync(path, SearchJson.Default.SearchPage, ct) ??
               throw new JsonException("Missing search results.");
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(SearchPage))]
internal partial class SearchJson : JsonSerializerContext;
