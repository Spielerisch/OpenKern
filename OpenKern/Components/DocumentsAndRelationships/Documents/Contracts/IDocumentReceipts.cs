using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

internal interface IDocumentReceipts
{
    Task<DocumentWriteResult?> ReplayAsync(Guid workspaceId, ActorIdentity actor, Guid key, string operation,
        string target, long? expectedRevision, JsonElement fields, CancellationToken ct);

    void Record(DocumentWriteResult result);
    void RecordArchivedAction(DocumentWriteResult result, string action, string? state);

    Task<bool> CanReplayInStatesAsync(Guid workspaceId, ActorIdentity actor, Guid key, Guid documentId, string action,
        IReadOnlyList<string> allowedStates, CancellationToken ct);
}