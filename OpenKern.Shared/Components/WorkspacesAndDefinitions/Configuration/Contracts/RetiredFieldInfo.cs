using System.Text.Json.Serialization;

namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;

public sealed record RetiredFieldInfo(
    string TypeId,
    string FieldId,
    string Label,
    string[] ReadRoles,
    string? TargetType,
    int RetiredVersion,
    DateTimeOffset? PurgedAt)
{
    public string? OnTargetDelete { get; init; }
    public string[] ReadStates { get; init; } = [];
    public bool ShowRestrictedIds { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RetiredFieldAccess(string[]? ReadRoles = null)
{
    public string[]? ReadStates { get; init; }
    public bool? ShowRestrictedIds { get; init; }
}