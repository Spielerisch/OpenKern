using System.Text.Json;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Business;

internal sealed class MigrationDocuments(
    IDocumentAccess access,
    ISubjectDirectory subjects,
    IMigrationDocumentStore documents,
    IRelationshipRules relationships,
    ITransitionAttempts attempts,
    IDocumentDefinitionSource definitions) : IMigrationDocuments
{
    public async Task<MigrationDocumentReview> EvaluateAsync(Guid workspaceId, WorkspaceDefinition candidate,
        IReadOnlyList<StateMapping> mappings, IReadOnlyList<FieldBackfill> backfills, CancellationToken ct)
    {
        var reviewer = await access.ForCallerAsync(workspaceId, ct);
        var targets = mappings.ToDictionary(m => (m.TypeId, m.From), m => m.To);
        var diagnostics = new List<MigrationDocumentDiagnostic>();
        var uniqueGroups = new Dictionary<(string Type, int Rule, string Digest), UniqueGroup>();
        var ready = await CheckArchiveAccessAsync(workspaceId, reviewer, candidate, diagnostics, ct);
        var canWrite = true;
        var copyRules = backfills.Where(b => b.SourceFieldId is not null).ToDictionary(b => (b.TypeId, b.FieldId));
        var copiesByType = copyRules.Values.ToLookup(b => b.TypeId);
        var referenceTargets = new Dictionary<(string TypeId, string FieldId), HashSet<Guid>>();
        var people = new List<BackfillPeople>();
        var inspectedDirectories = new HashSet<(string TypeId, string FieldId)>();
        var textTargets = candidate.DocumentTypes.Where(t => reviewer.Definition.DocumentTypes.ContainsKey(t.Key))
            .SelectMany(t => t.Value.Fields.Where(f => f.Value.Type == "text" &&
                FieldBackfill.CanTarget(reviewer.Definition.DocumentTypes[t.Key].Fields.GetValueOrDefault(f.Key), f.Value))
                .Select(f => new FieldBackfill(t.Key, f.Key))).ToLookup(b => b.TypeId);

        void DescribePeople(string typeId, DocumentAuthority actor, JsonElement values)
        {
            var type = candidate.DocumentTypes[typeId];
            foreach (var target in textTargets[typeId])
            {
                if (inspectedDirectories.Contains((typeId, target.FieldId)) || !actor.CanReadBackfill(typeId, type, target) ||
                    !actor.CanWriteBackfill(typeId, type, target.FieldId)) continue;
                inspectedDirectories.Add((typeId, target.FieldId));
                var field = type.Fields[target.FieldId];
                var input = new ReadableField(target.FieldId, field.Label, field.Type, false, null);
                if (subjects.Describe(workspaceId, typeId, input, values, true).SubjectChoices is { } choices)
                    people.Add(new BackfillPeople(typeId, target.FieldId, choices));
            }
        }

        // Match the document create form for an empty type. Other editors get choices from readable active records.
        foreach (var group in textTargets)
            if (reviewer.CanAct(group.Key, "create"))
            {
                var empty = JsonSerializer.SerializeToElement(new Dictionary<string, string>());
                DescribePeople(group.Key, reviewer.ForRecord(reviewer.Definition.DocumentTypes[group.Key].Workflow?.InitialState, empty), empty);
            }

        var filledIds = new List<Guid>();
        await foreach (var doc in documents.ReadAsync(workspaceId, reviewer.Definition, candidate, backfills, ct))
        {
            var readable = reviewer.CanReadDocument(doc.TypeId, doc.DocumentId);
            var rowReviewer = reviewer.ForRecord(doc.State, doc.OriginalFields);
            if (!candidate.DocumentTypes.TryGetValue(doc.TypeId, out var type))
            {
                ready = false;
                if (readable)
                    diagnostics.Add(new MigrationDocumentDiagnostic(doc.DocumentId, doc.TypeId, "unknown_type",
                        "The proposed definition omits this document type."));
                continue;
            }

            if (readable && !doc.Archived)
                DescribePeople(doc.TypeId, rowReviewer, doc.OriginalFields);
            if (!doc.Archived)
                foreach (var copy in copiesByType[doc.TypeId])
                {
                    if (doc.OriginalFields.TryGetProperty(copy.FieldId, out var existing) &&
                        FieldValues.HasRequiredValue(type.Fields[copy.FieldId], existing)) continue;
                    // Reading the source requires permission even when it turns out to be empty.
                    var source = copy.SourceFieldId!;
                    canWrite &= readable && (doc.OriginalFields.TryGetProperty(source, out var value)
                        ? rowReviewer.CanReadValue(doc.TypeId, source, value) : rowReviewer.CanReadField(doc.TypeId, source));
                }

            if (doc.Fills.Length > 0) filledIds.Add(doc.DocumentId);
            foreach (var fill in doc.Fills)
            {
                var visible = readable && rowReviewer.CanReadBackfill(doc.TypeId, type, fill);
                var writable = visible && rowReviewer.CanWriteBackfill(doc.TypeId, type, fill.FieldId);
                canWrite &= writable;
                if (type.Fields[fill.FieldId].TargetType is not null)
                {
                    var key = (doc.TypeId, fill.FieldId);
                    if (!referenceTargets.TryGetValue(key, out var ids)) referenceTargets[key] = ids = [];
                    ids.UnionWith(ReferenceIds.Read(fill.Value));
                }
                if (visible)
                {
                    var label = type.Fields[fill.FieldId].Label;
                    var message = fill.SourceFieldId is { } source
                        ? $"Copy {reviewer.Definition.DocumentTypes[doc.TypeId].Fields[source].Label} to {label}."
                        : $"Fill missing {label}.";
                    diagnostics.Add(new MigrationDocumentDiagnostic(doc.DocumentId, doc.TypeId, "field_backfilled", message,
                        fill.FieldId)
                    {
                        ProposedValue = fill.Value,
                        EditPermissionRequired = !writable && rowReviewer.CanExplainBackfillEditDenial(doc.TypeId, type, fill.FieldId)
                    });
                }
            }

            bool CanReadInput(string fieldId, bool valueSpecific)
            {
                if (doc.Fills.FirstOrDefault(b => b.FieldId == fieldId) is { } fill)
                    return rowReviewer.CanReadBackfill(doc.TypeId, type, fill);
                if (doc.Fields.TryGetProperty(fieldId, out var value) && FieldValues.HasRequiredValue(type.Fields[fieldId], value))
                    return valueSpecific ? rowReviewer.CanReadValue(doc.TypeId, fieldId, value)
                        : rowReviewer.CanReadField(doc.TypeId, fieldId);
                var rule = copyRules.GetValueOrDefault((doc.TypeId, fieldId)) ?? new FieldBackfill(doc.TypeId, fieldId);
                return rowReviewer.CanReadBackfill(doc.TypeId, type, rule);
            }

            foreach (var key in doc.UniqueKeys)
            {
                var groupKey = (doc.TypeId, key.Rule, key.Digest);
                if (!uniqueGroups.TryGetValue(groupKey, out var group))
                {
                    group = new UniqueGroup();
                    uniqueGroups.Add(groupKey, group);
                }

                if (++group.Count > 1) ready = false;
                if (readable && type.Unique[key.Rule].All(field => CanReadInput(field, true)))
                    group.VisibleMembers.Add(doc.DocumentId);
            }

            // Archive access is checked separately. Do not map the captured state or backfill archives.
            if (doc.Archived) continue;
            var state = doc.State;
            if (targets.TryGetValue((doc.TypeId, state), out var destination))
            {
                if (readable)
                    diagnostics.Add(new MigrationDocumentDiagnostic(doc.DocumentId, doc.TypeId, "state_mapped",
                        "The mapping will change the workflow state.",
                        FromState: state, ToState: destination));
                state = destination;
            }

            var validState = type.Workflow is null
                ? state is null
                : state is not null && type.Workflow.States.ContainsKey(state);
            if (!validState)
            {
                ready = false;
                if (readable)
                    diagnostics.Add(new MigrationDocumentDiagnostic(doc.DocumentId, doc.TypeId,
                        "state_mapping_required",
                        state is null ? "Map unassigned records to the initial state of the new workflow."
                            : "The current state requires a mapping for the proposed workflow.", FromState: doc.State));
            }

            foreach (var (fieldId, field) in type.Fields)
            {
                if (!field.Required || (doc.Fields.TryGetProperty(fieldId, out var value) &&
                                        FieldValues.HasRequiredValue(field, value)))
                    continue;
                ready = false;
                if (readable && CanReadInput(fieldId, false))
                {
                    var source = copyRules.GetValueOrDefault((doc.TypeId, fieldId))?.SourceFieldId;
                    var message = source is null ? $"Field '{fieldId}' is required."
                        : $"Field '{fieldId}' is required and its source '{source}' is empty.";
                    diagnostics.Add(new MigrationDocumentDiagnostic(doc.DocumentId, doc.TypeId, "required_field", message, fieldId));
                }
            }

            foreach (var failure in FieldComparisons.Failed(type, doc.Fields))
            {
                ready = false;
                if (readable && CanReadInput(failure.Field, false) && CanReadInput(failure.OtherField, false))
                    diagnostics.Add(new MigrationDocumentDiagnostic(doc.DocumentId, doc.TypeId, "field_comparison",
                        FieldComparisons.Explain(failure), failure.Field) { BlockingFields = [failure.Field, failure.OtherField] });
            }
        }

        // The document stream is closed before querying target eligibility in this same transaction.
        foreach (var (key, ids) in referenceTargets)
        {
            var field = candidate.DocumentTypes[key.TypeId].Fields[key.FieldId];
            var invalid = await relationships.IneligibleBackfillTargetsAsync(workspaceId, field, ids.ToArray(), mappings, ct);
            if (invalid.Count == 0) continue;
            ready = false;
            for (var index = 0; index < diagnostics.Count; index++)
            {
                var impact = diagnostics[index];
                if (impact.Code == "field_backfilled" && impact.TypeId == key.TypeId && impact.Field == key.FieldId &&
                    ReferenceIds.Read(impact.ProposedValue).Any(invalid.Contains))
                    diagnostics[index] = impact with { Code = "invalid_reference", ProposedValue = null,
                        Message = "The proposed reference target is unavailable." };
            }
        }

        if (filledIds.Count > 0)
        {
            var pending = await attempts.PendingDocumentsAsync(workspaceId, filledIds.ToArray(), ct);
            if (pending.Count > 0) ready = false;
            foreach (var impact in diagnostics.Where(d => d.Code == "field_backfilled" && pending.Contains(d.DocumentId))
                         .DistinctBy(d => d.DocumentId).ToArray())
                diagnostics.Add(new MigrationDocumentDiagnostic(impact.DocumentId, impact.TypeId, "transition_pending",
                    "Finish or cancel the pending transition before filling this record."));
        }

        // A conflict is disclosable only when a pair of fully visible documents
        // demonstrates it. Hidden peers never change the visible group's shape.
        foreach (var (key, group) in uniqueGroups)
        {
            if (group.VisibleMembers.Count < 2) continue;
            var fields = candidate.DocumentTypes[key.Type].Unique[key.Rule];
            foreach (var id in group.VisibleMembers)
                diagnostics.Add(new MigrationDocumentDiagnostic(id, key.Type, "unique_conflict",
                    $"The combination of fields ({string.Join(", ", fields)}) must be unique.") { BlockingFields = fields });
        }

        return new MigrationDocumentReview(ready, diagnostics.OrderBy(d => d.DocumentId)
            .ThenBy(d => d.Code, StringComparer.Ordinal)
            .ThenBy(d => d.Field, StringComparer.Ordinal).ThenBy(d => d.Message, StringComparer.Ordinal).ToArray(), canWrite) { BackfillPeople = people };
    }

    private async Task<bool> CheckArchiveAccessAsync(Guid workspaceId, DocumentAuthority reviewer,
        WorkspaceDefinition candidate, List<MigrationDocumentDiagnostic> diagnostics, CancellationToken ct)
    {
        var restricted = new Dictionary<string, string[]>();
        foreach (var (typeId, live) in reviewer.Definition.DocumentTypes)
        {
            if (!candidate.DocumentTypes.TryGetValue(typeId, out var type)) continue;
            var actions = type.ActionStates.Where(pair => DocumentTypeDefinition.UsesArchiveState(pair.Key) &&
                (!live.ActionStates.TryGetValue(pair.Key, out var prior) || prior.Except(pair.Value).Any()))
                .Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray();
            if (actions.Length > 0) restricted.Add(typeId, actions);
        }
        var changes = ArchiveReadChanges(reviewer.Definition, candidate).ToLookup(c => (c.TypeId, c.State));
        var types = restricted.Keys.Union(changes.Select(c => c.Key.TypeId)).ToArray();
        if (types.Length == 0) return true;

        var ready = true;
        await foreach (var archive in documents.ArchivedStatesAsync(workspaceId, types, ct))
        {
            var (id, typeId, state) = archive;
            var type = candidate.DocumentTypes[typeId];
            // A deliberate restriction on a current state remains valid. Check for access lost
            // on a captured state that no longer exists, including archives predating a workflow.
            if (state is not null && type.Workflow?.States.ContainsKey(state) == true) continue;
            var readable = reviewer.CanReadDocument(typeId, id);
            if (readable && state is not null)
                foreach (var change in changes[(typeId, state)])
                    if (change.Field is null || reviewer.ForState(state).CanReadField(typeId, change.Field))
                        diagnostics.Add(new MigrationDocumentDiagnostic(id, typeId, "archive_read_changed",
                            change.Message, change.Field, FromState: state));

            if (!restricted.TryGetValue(typeId, out var actions)) continue;
            var live = reviewer.Definition.DocumentTypes[typeId];
            var lost = actions.Where(action =>
                (!live.ActionStates.TryGetValue(action, out var prior) || prior.Contains(state)) &&
                !type.ActionStates[action].Contains(state)).ToArray();
            if (lost.Length == 0) continue;
            ready = false;
            if (!readable) continue;
            var remedy = state is null
                ? "This archive has no state. Leave these actions unrestricted by state."
                : "Declare the captured state in historicalStates and allow it for these actions.";
            diagnostics.Add(new MigrationDocumentDiagnostic(id, typeId, "archive_state_restricted",
                $"The archive would lose access to {string.Join(", ", lost)}. {remedy}", FromState: state));
        }
        return ready;
    }

    // A changed conditional grant or field restriction may be intentional. Report only
    // explicit state references lost during removal, without assuming effective role membership.
    private static IEnumerable<ArchiveReadChange> ArchiveReadChanges(WorkspaceDefinition live, WorkspaceDefinition candidate)
    {
        foreach (var (typeId, current) in live.DocumentTypes)
        {
            if (current.Workflow is null || !candidate.DocumentTypes.TryGetValue(typeId, out var next)) continue;
            var removed = current.Workflow.States.Keys.Where(id => next.Workflow?.States.ContainsKey(id) != true).ToHashSet();
            if (removed.Count == 0) continue;
            foreach (var (fieldId, field) in current.Fields)
            {
                if (!next.Fields.TryGetValue(fieldId, out var replacement) || replacement.ReadStates.Count == 0) continue;
                foreach (var state in field.ReadStates.Where(removed.Contains).Except(replacement.ReadStates))
                    yield return new ArchiveReadChange(typeId, state,
                        $"The proposed readStates for '{fieldId}' exclude this archive.", fieldId);
            }
            foreach (var (roleId, role) in live.Roles)
            {
                if (!role.Documents.TryGetValue(typeId, out var grant) || grant.Actions.Contains("read") ||
                    candidate.Roles.GetValueOrDefault(roleId)?.Documents.GetValueOrDefault(typeId) is not { } proposed ||
                    proposed.Actions.Contains("read")) continue;
                var states = grant.ReadWhen.SelectMany(r => r.States ?? []).Where(removed.Contains);
                foreach (var state in states.Except(proposed.ReadWhen.SelectMany(r => r.States ?? [])))
                    yield return new ArchiveReadChange(typeId, state,
                        $"The state-based read grant for role '{roleId}' will no longer match this archive.");
            }
        }
    }

    private sealed record ArchiveReadChange(string TypeId, string State, string Message, string? Field = null);

    public async Task ApplyAsync(Guid workspaceId, WorkspaceDefinition candidate, IReadOnlyList<StateMapping> mappings,
        IReadOnlyList<FieldBackfill> backfills,
        ActorIdentity actor, CancellationToken ct)
    {
        var live = await definitions.GetActiveRulesAsync(workspaceId, ct);
        await documents.ApplyAsync(workspaceId, live, candidate, mappings, backfills, actor, ct);
    }

    private sealed class UniqueGroup
    {
        public int Count { get; set; }
        public List<Guid> VisibleMembers { get; } = [];
    }
}
