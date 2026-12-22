using System.Text.Json.Serialization;

namespace OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

public sealed record DocumentCapabilities(
    bool Pending,
    IReadOnlyList<string> EditableFields,
    IReadOnlyDictionary<string, TransitionCapability> Transitions)
{
    public bool CanArchive { get; init; }
    public bool CanRestore { get; init; }
    public bool CanReadHistory { get; init; }
}

public sealed record TransitionCapability(IReadOnlyList<string> RequiredFields)
{
    public required string Label { get; init; }
    public required string TargetState { get; init; }
    public required string TargetLabel { get; init; }
    public bool RequiresCheck { get; init; }
    public required string[] InputFields { get; init; }
}

public sealed record ReadableField(string FieldId, string Label, string Type, bool Multiple, string? TargetType)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? SubjectChoices { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SubjectLabel { get; init; }
    public bool Required { get; init; }
    public IReadOnlyList<string> EligibleStates { get; init; } = [];
    public bool CanReplaceSet { get; init; } = true;
}
