using System.Text.Json;

namespace OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Data;

internal sealed class WorkspaceAuditEntry
{
    public Guid Id { get; init; }
    public Guid WorkspaceId { get; init; }
    public Guid? ProposalId { get; init; }
    public Guid? DocumentId { get; init; }
    public JsonElement? Delivery { get; init; }
    public string? DocumentNumber { get; init; }
    public string? TypeId { get; init; }
    public string? FieldId { get; init; }
    public string? RoleId { get; init; }
    public Guid? PurgeRequestId { get; init; }
    public string[]? PreviousReadRoles { get; init; }
    public string[]? ReadRoles { get; init; }
    public string[]? PreviousReadStates { get; init; }
    public string[]? ReadStates { get; init; }
    public bool? PreviousShowRestrictedIds { get; init; }
    public bool? ShowRestrictedIds { get; init; }
    public string? TargetIssuer { get; init; }
    public string? TargetSubject { get; init; }
    public int Version { get; init; }
    public required string Action { get; init; }
    public required string ActorIssuer { get; init; }
    public required string ActorSubject { get; init; }
    public DateTimeOffset RecordedAt { get; init; }
}