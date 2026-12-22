using System.Text.Json;

namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Data;

internal sealed class DefinitionVersion
{
    public Guid WorkspaceId { get; init; }
    public int Version { get; init; }
    public required JsonElement Definition { get; init; }
}