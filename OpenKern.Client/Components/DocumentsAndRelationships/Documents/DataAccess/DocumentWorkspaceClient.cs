using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;

namespace OpenKern.Client.Components.DocumentsAndRelationships.Documents.DataAccess;

internal sealed record DocumentProblem(string? Code, string? Detail, string? TraceId);

internal sealed class DocumentRequestException(HttpStatusCode status, DocumentProblem? problem)
    : HttpRequestException(problem?.Detail ?? $"Request failed ({(int)status}).", null, status)
{
    public string? Code => problem?.Code;
    public string? TraceId => problem?.TraceId;
}

internal sealed class DocumentWorkspaceClient(HttpClient api)
{
    internal const int ReferencePageSize = 50;

    private static string Root(Guid workspace)
    {
        return $"workspaces/{workspace:D}/documents";
    }

    private static string Localized(string url)
    {
        return CultureInfo.CurrentUICulture.Name is { Length: > 0 } language
            ? url + (url.Contains('?') ? "&" : "?") + "language=" + Uri.EscapeDataString(language)
            : url;
    }

    private async Task<T> ReadAsync<T>(string url, JsonTypeInfo<T> type, CancellationToken ct)
    {
        return await api.GetFromJsonAsync(Localized(url), type, ct) ??
               throw new JsonException("Missing document response.");
    }

    public Task<DocumentTypeEntry[]> TypesAsync(Guid workspace, CancellationToken ct)
    {
        return ReadAsync(Root(workspace) + "/types", DocumentJson.Default.DocumentTypeEntryArray, ct);
    }

    public Task<DocumentCollection> ListAsync(Guid workspace, string type, int offset, IReadOnlyList<string> states,
        CancellationToken ct, string? referenceText = null)
    {
        return ReadAsync(Root(workspace) + "?typeId=" + Uri.EscapeDataString(type) +
                         $"&offset={offset}&limit={ReferencePageSize}" +
                         (string.IsNullOrEmpty(referenceText) ? "" : "&referenceText=" + Uri.EscapeDataString(referenceText)) +
                         string.Concat(states.Select(s => "&states=" + Uri.EscapeDataString(s))),
            DocumentJson.Default.DocumentCollection, ct);
    }

    public Task<ArchivePage> ArchivePageAsync(Guid workspace, string? type, int offset, CancellationToken ct, string? text = null)
    {
        return ReadAsync(
            $"{Root(workspace)}/archive?offset={offset}" +
            (type is null ? "" : "&typeId=" + Uri.EscapeDataString(type)) +
            (string.IsNullOrEmpty(text) ? "" : "&text=" + Uri.EscapeDataString(text)),
            DocumentJson.Default.ArchivePage, ct);
    }

    public Task<DocumentRestoreForm> RestoreFormAsync(Guid workspace, Guid id, string? state, CancellationToken ct)
    {
        return ReadAsync(
            $"{Root(workspace)}/{id:D}/restore-form" + (state is null ? "" : "?state=" + Uri.EscapeDataString(state)),
            DocumentJson.Default.DocumentRestoreForm, ct);
    }

    public async Task<DocumentWriteResult> ArchiveAsync(Guid workspace, Guid id, long revision, Guid key,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Root(workspace)}/{id:D}/archive");
        request.Content = JsonContent.Create(new ArchiveDocument(revision), DocumentJson.Default.ArchiveDocument);
        return await SendWriteAsync(request, key, ct);
    }

    public async Task<DocumentWriteResult> RestoreAsync(Guid workspace, Guid id, RestoreDocument restore, Guid key,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Root(workspace)}/{id:D}/restore");
        request.Content = JsonContent.Create(restore, DocumentJson.Default.RestoreDocument);
        return await SendWriteAsync(request, key, ct);
    }

    public Task<DocumentView> OpenAsync(Guid workspace, Guid id, CancellationToken ct)
    {
        return ReadAsync(Root(workspace) + "/" + id.ToString("D"), DocumentJson.Default.DocumentView, ct);
    }

    public Task<DocumentHistoryPage> HistoryAsync(Guid workspace, Guid id, long? before, long? revision,
        CancellationToken ct)
    {
        var query = revision.HasValue ? "?revision=" + revision.Value.ToString(CultureInfo.InvariantCulture)
            : before.HasValue ? "?before=" + before.Value.ToString(CultureInfo.InvariantCulture) : "";
        return ReadAsync($"{Root(workspace)}/{id:D}/history/page" + query, DocumentJson.Default.DocumentHistoryPage,
            ct);
    }

    private static string Incoming(Guid workspace, Guid target)
    {
        return $"{Root(workspace)}/{target:D}/incoming";
    }

    public Task<IncomingRelationship[]> RelationshipsAsync(Guid workspace, Guid target, CancellationToken ct)
    {
        return ReadAsync(Incoming(workspace, target) + "/relationships", DocumentJson.Default.IncomingRelationshipArray,
            ct);
    }

    public Task<IncomingDocumentPage> MembersAsync(Guid workspace, Guid target, IncomingRelationship relation,
        int offset, CancellationToken ct, bool candidates = false, string? text = null)
    {
        return ReadAsync(Incoming(workspace, target) + "?ownerType=" + Uri.EscapeDataString(relation.OwnerType) +
                         "&field=" + Uri.EscapeDataString(relation.Field.FieldId) + "&offset=" + offset +
                         (candidates ? "&candidates=true" : "") +
                         (string.IsNullOrEmpty(text) ? "" : "&text=" + Uri.EscapeDataString(text)),
            DocumentJson.Default.IncomingDocumentPage, ct);
    }

    public async Task<DocumentWriteResult> SetMembershipAsync(Guid workspace, Guid target,
        LinkMembershipRequest change, bool add, Guid key, CancellationToken ct)
    {
        var path = Incoming(workspace, target) + (add ? "/add" : "/remove");
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Content = JsonContent.Create(change, DocumentJson.Default.LinkMembershipRequest);
        return await SendWriteAsync(request, key, ct);
    }

    public async Task<DocumentWriteResult> MoveAsync(Guid workspace, Guid source, MoveReferenceRequest move, Guid key,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Incoming(workspace, source) + "/move");
        request.Content = JsonContent.Create(move, DocumentJson.Default.MoveReferenceRequest);
        return await SendWriteAsync(request, key, ct);
    }

    public async Task<DocumentCreateForm> FormAsync(Guid workspace, string type, JsonElement values,
        CancellationToken ct)
    {
        using var response = await api.PostAsJsonAsync(Localized(Root(workspace) + "/create-form"),
            new CreateDocument(type, values), DocumentJson.Default.CreateDocument, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(DocumentJson.Default.DocumentCreateForm, ct) ??
               throw new JsonException("Missing form.");
    }

    public async Task<DocumentWriteResult> SaveAsync(Guid workspace, string type, DocumentView? original,
        JsonElement patch, Guid key, CancellationToken ct)
    {
        using var request = original is null
            ? new HttpRequestMessage(HttpMethod.Post, Root(workspace))
            {
                Content = JsonContent.Create(new CreateDocument(type, patch), DocumentJson.Default.CreateDocument)
            }
            : new HttpRequestMessage(HttpMethod.Patch, Root(workspace) + "/" + original.DocumentId.ToString("D"))
            {
                Content = JsonContent.Create(new EditDocument(patch, original.Revision),
                    DocumentJson.Default.EditDocument)
            };
        return await SendWriteAsync(request, key, ct);
    }

    private async Task<DocumentWriteResult> SendWriteAsync(HttpRequestMessage request, Guid key, CancellationToken ct)
    {
        request.Headers.Add("Idempotency-Key", key.ToString("D"));
        using var response = await api.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            DocumentProblem? problem = null;
            if (response.Content.Headers.ContentType?.MediaType == "application/problem+json")
                problem = await response.Content.ReadFromJsonAsync(DocumentJson.Default.DocumentProblem, ct);
            throw new DocumentRequestException(response.StatusCode, problem);
        }

        return await response.Content.ReadFromJsonAsync(DocumentJson.Default.DocumentWriteResult, ct) ??
               throw new JsonException("Missing write receipt.");
    }
}
