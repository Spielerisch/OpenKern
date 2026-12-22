using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Business;

internal sealed class RelationshipRules(ReferenceTargets targets, IRetiredFields retiredFields) : IRelationshipRules
{
    public async Task<HashSet<Guid>> IneligibleBackfillTargetsAsync(Guid workspaceId, FieldDefinition field, Guid[] ids,
        IReadOnlyList<StateMapping> mappings, CancellationToken ct)
    {
        var states = FieldBackfill.EligibleLiveTargetStates(field, mappings);
        if (field.EligibleStates.Count > 0 && states.Length == 0) return ids.ToHashSet();
        var eligible = await targets.EligibleIdsAsync(workspaceId, field.TargetType!, ids, states, ct);
        return ids.Except(eligible).ToHashSet();
    }

    public async Task ValidateDeletionAsync(Guid workspaceId, string targetType, Guid targetId,
        WorkspaceDefinition definition, CancellationToken ct)
    {
        var blocking = new List<(string TypeId, string FieldId)>();
        foreach (var (typeId, type) in definition.DocumentTypes)
        foreach (var (fieldId, field) in type.Fields)
            if (field.TargetType == targetType && field.OnTargetDelete != "preserve")
                blocking.Add((typeId, fieldId));

        foreach (var field in await retiredFields.ListAsync(workspaceId, ct))
            if (field.TargetType == targetType && field.PurgedAt is null && field.OnTargetDelete != "preserve")
                blocking.Add((field.TypeId, field.FieldId));

        if (blocking.Count > 0 && await targets.HasIncomingLinkAsync(workspaceId, targetId, blocking, ct))
            throw new WorkspaceProblemException(409, "deletion_blocked", "An existing relationship prevents deletion.");
    }

    public async Task ValidateNewLinksAsync(Guid workspaceId, DocumentTypeDefinition type, JsonElement previous,
        JsonElement edits, JsonElement proposed, CancellationToken ct)
    {
        foreach (var edit in edits.EnumerateObject())
        {
            var field = type.Fields[edit.Name];
            var targetType = field.TargetType;
            if (targetType is null || !proposed.TryGetProperty(edit.Name, out var value)) continue;
            previous.TryGetProperty(edit.Name, out var old);
            var added = ReferenceIds.Read(value).Except(ReferenceIds.Read(old)).ToArray();
            if (added.Length > 0 &&
                !await targets.AllEligibleAsync(workspaceId, targetType, added, field.EligibleStates, ct))
                throw new WorkspaceProblemException(422, "invalid_reference",
                    "The referenced document is unavailable.");
        }
    }
}