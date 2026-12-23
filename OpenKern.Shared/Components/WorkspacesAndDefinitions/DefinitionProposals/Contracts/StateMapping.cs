using System.Text.Json.Serialization;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StateMapping(string TypeId, [property: JsonRequired] string? From, string To);

public sealed record ProposalStaged(Guid WorkspaceId, Guid ProposalId, int? BaseVersion);
