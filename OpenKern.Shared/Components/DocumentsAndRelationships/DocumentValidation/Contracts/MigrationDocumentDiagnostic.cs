using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;

public sealed record MigrationDocumentDiagnostic(
    Guid DocumentId,
    string TypeId,
    string Code,
    string Message,
    string? Field = null,
    string? FromState = null,
    string? ToState = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? ProposedValue { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EditPermissionRequired { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? BlockingFields { get; init; }
}
