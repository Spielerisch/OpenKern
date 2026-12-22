using System.Text.Json;

namespace OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;

public sealed record WorkspaceHistoryItem(
    Guid Id,
    string Action,
    int Version,
    Guid? ProposalId,
    Guid? DocumentId,
    string? TypeId,
    string? FieldId,
    Guid? PurgeRequestId,
    string ActorIssuer,
    string ActorSubject,
    string? TargetIssuer,
    string? TargetSubject,
    DateTimeOffset RecordedAt,
    string[]? PreviousReadRoles,
    string[]? ReadRoles)
{
    public string? DocumentNumber { get; init; }
    public string[]? PreviousReadStates { get; init; }
    public string[]? ReadStates { get; init; }
    public bool? PreviousShowRestrictedIds { get; init; }
    public bool? ShowRestrictedIds { get; init; }
    public JsonElement? Delivery { get; init; }
    public string? RoleId { get; init; }
}