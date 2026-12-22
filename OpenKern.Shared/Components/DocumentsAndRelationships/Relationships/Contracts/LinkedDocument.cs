using System.Text.Json.Serialization;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;

public sealed record LinkedDocument(Guid DocumentId, string? Number, string? State, long Revision)
{
    public string? Label { get; init; }
    public bool CanMove { get; init; }
    public bool CanChangeMembership { get; init; }
}

public sealed record IncomingRelationship(string OwnerType, string OwnerLabel, ReadableField Field, bool CanCreate)
{
    public bool CanAdd { get; init; }
}

public sealed record IncomingDocumentPage(IReadOnlyList<LinkedDocument> Items, long Total);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MoveReferenceRequest(
    string OwnerType,
    string Field,
    [property: JsonRequired] Guid DocumentId,
    [property: JsonRequired] Guid NewTargetId,
    long? ExpectedRevision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LinkMembershipRequest(
    string OwnerType,
    string Field,
    [property: JsonRequired] Guid DocumentId,
    long? ExpectedRevision);