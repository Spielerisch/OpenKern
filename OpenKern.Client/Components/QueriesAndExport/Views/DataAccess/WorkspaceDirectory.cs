using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using OpenKern.Client.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Client.Configuration;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Client.Components.QueriesAndExport.Views.DataAccess;

internal sealed class WorkspaceDirectory(HttpClient api) : IWorkspaceDirectory, ISavedViewPages
{
    public async Task<ViewPage> QueryAsync(Guid workspaceId, DocumentTableQuery query, int offset, int limit,
        string? language, CancellationToken ct, string? text = null)
    {
        var path = $"workspaces/{workspaceId:D}/views/query?offset={offset}&limit={limit}";
        if (!string.IsNullOrEmpty(text)) path += "&text=" + Uri.EscapeDataString(text);
        if (!string.IsNullOrEmpty(language)) path += "&language=" + Uri.EscapeDataString(language);
        using var response = await api.PostAsJsonAsync(path, query, DirectoryJson.Default.DocumentTableQuery, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(DirectoryJson.Default.ViewPage, ct) ?? throw new JsonException();
    }

    public Task<ViewPage> ReadAsync(Guid workspaceId, string viewId, int offset, int limit, string? language,
        CancellationToken ct, string? sortDirection, string? text = null)
    {
        return ReadAsync(
            $"workspaces/{workspaceId:D}/views/run?viewId={Uri.EscapeDataString(viewId)}&scope=active&offset={offset}&limit={limit}" +
            ViewOptions.Encode(sortDirection, text),
            language, DirectoryJson.Default.ViewPage, ct);
    }

    public Task<WorkspaceCatalog> ListWorkspacesAsync(string? language, CancellationToken ct)
    {
        return ReadAsync("workspaces", language, DirectoryJson.Default.WorkspaceCatalog, ct);
    }

    public async Task<IReadOnlyList<SharedViewEntry>> ListViewsAsync(Guid workspaceId, string? language,
        CancellationToken ct)
    {
        return await ReadAsync($"workspaces/{workspaceId:D}/views", language,
            DirectoryJson.Default.SharedViewEntryArray, ct);
    }

    private async Task<T> ReadAsync<T>(string path, string? language, JsonTypeInfo<T> type, CancellationToken ct)
    {
        if (language is not null)
        {
            if (!LanguageTag.IsValid(language))
                throw new ArgumentException(UiText.Get("Use a well-formed BCP 47 language tag."), nameof(language));
            path += (path.Contains('?') ? "&language=" : "?language=") + Uri.EscapeDataString(language);
        }

        return await api.GetFromJsonAsync(path, type, ct) ??
               throw new JsonException("The workspace directory returned an empty response.");
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(System.Text.Json.Nodes.JsonNode))]
[JsonSerializable(typeof(DocumentTableQuery))]
[JsonSerializable(typeof(ViewPage))]
[JsonSerializable(typeof(WorkspaceCatalog))]
[JsonSerializable(typeof(SharedViewEntry[]))]
internal partial class DirectoryJson : JsonSerializerContext;
