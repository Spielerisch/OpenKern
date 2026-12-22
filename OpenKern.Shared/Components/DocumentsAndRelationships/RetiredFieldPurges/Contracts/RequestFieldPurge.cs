using System.Text.Json.Serialization;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RequestFieldPurge(string TypeId, string FieldId);

public sealed record FieldPurgeReceipt(
    Guid PurgeId,
    Guid WorkspaceId,
    string TypeId,
    string FieldId,
    string Status,
    ActorIdentity RequestedBy,
    DateTimeOffset RequestedAt,
    ActorIdentity? ExecutedBy,
    DateTimeOffset? ExecutedAt);