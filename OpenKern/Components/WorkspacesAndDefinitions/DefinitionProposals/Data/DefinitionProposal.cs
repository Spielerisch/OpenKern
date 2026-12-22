using System.Text.Json;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Data;

internal sealed class DefinitionProposal
{
    public Guid WorkspaceId { get; init; }
    public Guid Id { get; init; }
    public int? BaseVersion { get; set; }
    public int? AppliedVersion { get; set; }
    public required JsonElement Definition { get; set; }
    public JsonElement? Backfills { get; set; }
    public JsonElement? Mappings { get; set; }
}