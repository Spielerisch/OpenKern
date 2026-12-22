namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Data;

internal sealed class RetiredField
{
    public Guid WorkspaceId { get; set; }
    public required string TypeId { get; set; }
    public required string FieldId { get; set; }
    public required string Label { get; set; }
    public required string[] ReadRoles { get; set; }
    public string[]? ReadStates { get; set; }
    public bool ShowRestrictedIds { get; set; }
    public string? TargetType { get; set; }
    public string? OnTargetDelete { get; set; }
    public int RetiredVersion { get; set; }
    public DateTimeOffset? PurgedAt { get; set; }
}