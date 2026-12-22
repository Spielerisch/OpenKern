using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProposalMappings(JsonElement[] Mappings);