using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;

namespace OpenKern.Client.Components.DocumentsAndRelationships.Documents.DataAccess;

internal sealed record IssueDetailSnapshot(DocumentView Document, PendingMove? Move);

internal sealed class IssueDetailReader(HttpClient api)
{
    internal async Task<IssueDetailSnapshot> ReadAsync(Guid workspace, Guid id, CancellationToken ct)
    {
        var path = $"workspaces/{workspace:D}/documents/{id:D}";
        var language = CultureInfo.CurrentUICulture.Name;
        var query = language.Length == 0 ? "" : "?language=" + Uri.EscapeDataString(language);

        async Task<DocumentView> ReadDocument()
        {
            return await api.GetFromJsonAsync(path + query, DocumentJson.Default.DocumentView, ct)
                   ?? throw new JsonException("Missing document.");
        }

        var document = await ReadDocument();
        if (document.Capabilities?.Pending != true) return new IssueDetailSnapshot(document, null);

        using var response = await api.GetAsync(path + "/attempts/current" + query, ct);
        response.EnsureSuccessStatusCode();
        // The check may have finished between the two reads. Get the committed revision.
        if (response.StatusCode == HttpStatusCode.NoContent) return new IssueDetailSnapshot(await ReadDocument(), null);
        var move = await response.Content.ReadFromJsonAsync(DocumentJson.Default.PendingMove, ct)
                   ?? throw new JsonException("Missing current attempt.");
        return new IssueDetailSnapshot(document, move);
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(IncomingDocumentPage))]
[JsonSerializable(typeof(IncomingRelationship[]))]
[JsonSerializable(typeof(LinkMembershipRequest))]
[JsonSerializable(typeof(MoveReferenceRequest))]
[JsonSerializable(typeof(DocumentView))]
[JsonSerializable(typeof(DocumentHistoryPage))]
[JsonSerializable(typeof(DocumentTypeEntry[]))]
[JsonSerializable(typeof(DocumentCollection))]
[JsonSerializable(typeof(ArchivePage))]
[JsonSerializable(typeof(DocumentRestoreForm))]
[JsonSerializable(typeof(ArchiveDocument))]
[JsonSerializable(typeof(RestoreDocument))]
[JsonSerializable(typeof(DocumentCreateForm))]
[JsonSerializable(typeof(CreateDocument))]
[JsonSerializable(typeof(EditDocument))]
[JsonSerializable(typeof(DocumentWriteResult))]
[JsonSerializable(typeof(DocumentProblem))]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(PendingMove))]
internal partial class DocumentJson : JsonSerializerContext;