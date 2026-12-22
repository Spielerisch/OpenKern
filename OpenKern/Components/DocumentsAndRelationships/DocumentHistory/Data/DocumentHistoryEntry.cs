using System.Text.Json;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Data;

internal sealed class DocumentHistoryEntry
{
    public Guid WorkspaceId { get; init; }
    public Guid DocumentId { get; init; }
    public long Revision { get; init; }
    public required string Action { get; init; }
    public string? TransactionId { get; init; }
    public string? FromState { get; init; }
    public string? ToState { get; init; }
    public required string ActorIssuer { get; init; }
    public required string ActorSubject { get; init; }
    public DateTimeOffset At { get; init; }
    public JsonElement Fields { get; init; }
    public JsonElement Changes { get; init; }
    public bool HasErasedChanges { get; init; }
}