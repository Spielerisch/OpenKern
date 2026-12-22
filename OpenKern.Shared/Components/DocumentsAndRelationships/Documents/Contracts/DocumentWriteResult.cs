using System.Text.Json;
using System.Text.Json.Serialization;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

public sealed record DocumentWriteResult(int Status, Guid DocumentId, long Revision, Guid? AttemptId = null);

public sealed record DocumentView(
    Guid DocumentId,
    string TypeId,
    string? Number,
    string? State,
    long Revision,
    JsonElement Fields)
{
    public bool Archived { get; init; }
    public string? TypeLabel { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<Guid, string>? ReferenceLabels { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayField { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DocumentCapabilities? Capabilities { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ReadableField>? FieldSchema { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ArchivedReferenceFields { get; init; }

    [JsonIgnore]
    public bool HasEditableFields => Capabilities is { } capabilities &&
                                     FieldSchema?.Any(input =>
                                         input.CanReplaceSet && capabilities.EditableFields.Contains(input.FieldId)) ==
                                     true;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, JsonElement>? CardFields { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, Guid[]>? RestrictedReferences { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, Guid[]>? DeletedReferenceIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? DeletedReferences { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StateLabel { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? FieldLabels { get; init; }
}

public sealed record DocumentRevision(
    Guid DocumentId,
    string TypeId,
    string? Number,
    long Revision,
    string Action,
    string? TransactionId,
    string? FromState,
    string? ToState,
    string ActorIssuer,
    string ActorSubject,
    DateTimeOffset At,
    JsonElement Fields,
    IReadOnlyDictionary<string, FieldChange> Changes)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, Guid[]>? RestrictedReferences { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, Guid[]>? DeletedReferenceIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? DeletedReferences { get; init; }

    public bool Archived => Action is "archive" or "redact";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StateLabel { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? FieldLabels { get; init; }
}

public sealed record FieldChange(JsonElement? OldValue, JsonElement? NewValue)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid[]? OldRestrictedIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid[]? NewRestrictedIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid[]? OldDeletedIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid[]? NewDeletedIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OldTargetDeleted { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NewTargetDeleted { get; init; }
}