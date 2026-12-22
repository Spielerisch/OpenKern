using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;

internal interface IRelationshipRules
{
    Task<HashSet<Guid>> IneligibleBackfillTargetsAsync(Guid workspaceId, FieldDefinition field, Guid[] ids,
        IReadOnlyList<StateMapping> mappings, CancellationToken ct);

    Task ValidateDeletionAsync(Guid workspaceId, string targetType, Guid targetId, WorkspaceDefinition definition,
        CancellationToken ct);

    Task ValidateNewLinksAsync(Guid workspaceId, DocumentTypeDefinition type, JsonElement previous,
        JsonElement edits, JsonElement proposed, CancellationToken ct);
}