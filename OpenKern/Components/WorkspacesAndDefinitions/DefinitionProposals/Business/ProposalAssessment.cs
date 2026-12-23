using System.Text.Json;
using Json.Pointer;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Business;

internal sealed class ProposalAssessment(
    IDefinitionVersions versions,
    IDefinitionValidator validator,
    IDestinationBindings destinations,
    IWorkspaceAccess access,
    IDocumentAccess documentAccess,
    IMigrationDocuments documents,
    IRetiredFields retiredFields,
    IRoleAssignmentStore assignments) : IProposalAssessment
{
    public async Task<ProposalPreview> InspectAsync(Guid workspaceId, ActiveDefinition? live,
        ProposalCandidate proposal,
        IReadOnlyList<StateMapping> mappings, bool enforceWriteAccess, CancellationToken ct)
    {
        var resolved = live is null || proposal.BaseVersion is null || proposal.AppliedVersion.HasValue
            ? new ResolvedDefinition(proposal.AppliedVersion is { } version
                ? await versions.GetVersionAsync(workspaceId, version, ct)
                : proposal.Definition, null, [])
            : await ResolveAsync(workspaceId, live, proposal, ct);
        var candidate = resolved.Definition;
        var retirements = new List<RetiringField>();
        IReadOnlyList<RoleAssignment> affected = [];
        if (resolved.Rules is not null && live is not null)
        {
            var current = Model(live.Definition);
            var removed = current.Roles.Keys.Except(resolved.Rules.Roles.Keys).ToArray();
            if (removed.Length > 0 &&
                await access.HasWorkspaceActionAsync(workspaceId, live.Definition, "assignRoles", ct))
                affected = await assignments.ForRolesAsync(workspaceId, removed, ct);
            foreach (var backfill in proposal.Backfills)
                try
                {
                    BackfillRules.Normalize(current, resolved.Rules, backfill);
                }
                catch (WorkspaceProblemException ex) when (ex.Code == "invalid_backfill")
                {
                    resolved.Issues.Add(new DefinitionIssue("invalid_backfill", "/backfills", ex.Message));
                }
            resolved.Issues.AddRange(CheckMappings(current, resolved.Rules, mappings));
            foreach (var (typeId, type) in current.DocumentTypes)
                if (resolved.Rules.DocumentTypes.TryGetValue(typeId, out var nextType))
                    foreach (var fieldId in type.Fields.Keys.Except(nextType.Fields.Keys))
                        retirements.Add(new RetiringField(typeId, fieldId));
        }

        // An independently valid edit can produce invalid references when merged
        // with another proposal. In that case only the configuration issues are available.
        var hasValidDefinition = resolved.Rules is not null || resolved.Issues.Count == 0;
        var missing = hasValidDefinition ? await destinations.GetMissingAsync(workspaceId, candidate, ct) : [];
        var admin = hasValidDefinition && (live is null
            ? access.HasBootstrapAdmin(candidate)
            : await access.CanPreserveAdminAsync(workspaceId, live.Definition, candidate, ct));
        var review = resolved.Rules is not null && resolved.Issues.Count == 0
            ? await documents.EvaluateAsync(workspaceId, resolved.Rules, mappings, proposal.Backfills, ct)
            : null;
        var canApply = hasValidDefinition && !proposal.AppliedVersion.HasValue && (live is null ||
            await access.HasWorkspaceActionAsync(workspaceId, live.Definition, "applyMigration", ct));
        if (canApply && live is not null)
            try
            {
                await RequireChangeRightsAsync(workspaceId, live.Definition, candidate, ct);
            }
            catch (WorkspaceProblemException ex) when (ex.Status == 403)
            {
                canApply = false;
            }

        var backfillAccessDenied = review is { CanWriteBackfills: false };
        if (enforceWriteAccess && backfillAccessDenied)
            throw new WorkspaceProblemException(403, "backfill_access_denied",
                "Activation requires read access to the source values and edit access to every affected record and destination field.");

        var visibleBackfills = proposal.Backfills;
        if (visibleBackfills.Length > 0)
        {
            var viewer = await documentAccess.ForCallerAsync(workspaceId, ct);
            var proposed = Model(proposal.Definition);
            visibleBackfills = visibleBackfills.Select(b =>
            {
                // A copy rule contains only configuration identifiers. Its values appear in authorized row impacts.
                if (b.SourceFieldId is not null) return b;
                var currentField = viewer.Definition.DocumentTypes[b.TypeId].Fields.ContainsKey(b.FieldId);
                var visible = (currentField || proposal.AppliedVersion is null) &&
                    viewer.CanReadBackfill(b.TypeId, proposed.DocumentTypes[b.TypeId], b);
                return visible ? b : b with { Value = JsonSerializer.SerializeToElement<object?>(null) };
            }).ToArray();
        }
        var previousMappings = proposal.PreviousMappings;
        return new ProposalPreview(proposal.Id, proposal.BaseVersion, candidate,
            proposal.AppliedVersion is null && resolved.Issues.Count == 0 && missing.Count == 0 && admin
            && previousMappings.Length == 0 && (review?.Ready ?? true) && !(canApply && backfillAccessDenied), missing)
        {
            Revision = ProposalRevision.Token(proposal, live?.Version), ActiveVersion = live?.Version,
            // Only overall readiness may reflect hidden rows or inputs. A specific permission
            // denial is disclosable when the caller can see the affected change and its inputs.
            CanApply = canApply && review?.Diagnostics.Any(d => d.EditPermissionRequired) != true,
            Backfills = visibleBackfills, BackfillPeople = review?.BackfillPeople ?? [],
            AppliedVersion = proposal.AppliedVersion, HasAdminMapping = admin, PreviousMappings = previousMappings,
            Mappings = mappings, DefinitionIssues = resolved.Issues, RetiringFields = retirements,
            Diagnostics = review?.Diagnostics ?? [], AffectedAssignments = affected
        };
    }

    public async Task<ResolvedDefinition> ResolveAsync(Guid workspaceId, ActiveDefinition live,
        ProposalCandidate proposal, CancellationToken ct)
    {
        var issues = new List<DefinitionIssue>();
        var effective = proposal.Definition;
        if (proposal.BaseVersion != live.Version)
        {
            var baseline = await versions.GetVersionAsync(workspaceId, proposal.BaseVersion!.Value, ct);
            effective = DefinitionMerge.Rebase(baseline, live.Definition, proposal.Definition, issues);
        }

        if (issues.Count > 0) return new ResolvedDefinition(effective, null, issues);
        var validation = validator.Validate(effective);
        if (validation.Definition is null)
        {
            issues.AddRange(validation.Issues);
            return new ResolvedDefinition(effective, null, issues);
        }

        var rules = validation.Definition.Model;
        foreach (var (id, oldType) in Model(live.Definition).DocumentTypes)
        {
            var path = JsonPointer.Create("documentTypes", id);
            if (!rules.DocumentTypes.TryGetValue(id, out var newType))
            {
                issues.Add(new DefinitionIssue("unsupported_type_removal", path.ToString(),
                    "Removing document types requires a retirement migration."));
                continue;
            }

            foreach (var (fieldId, oldField) in oldType.Fields)
            {
                var fieldPath = path.Combine("fields", fieldId).ToString();
                if (newType.Fields.TryGetValue(fieldId, out var field) && (oldField.Type != field.Type ||
                                                                           oldField.TargetType != field.TargetType ||
                                                                           oldField.Multiple != field.Multiple))
                    issues.Add(new DefinitionIssue("incompatible_field", fieldPath,
                        "Use a new field ID when changing the field type, reference target, or number of allowed targets."));
            }
        }

        foreach (var retired in await retiredFields.ListAsync(workspaceId, ct))
            if (rules.DocumentTypes.TryGetValue(retired.TypeId, out var type) &&
                type.Fields.ContainsKey(retired.FieldId))
                issues.Add(new DefinitionIssue("retired_field_id",
                    JsonPointer.Create("documentTypes", retired.TypeId, "fields", retired.FieldId).ToString(),
                    "A retired field ID is permanently reserved. Choose a new field ID."));

        return new ResolvedDefinition(effective, rules, issues);
    }

    public async Task RequireChangeRightsAsync(Guid workspaceId, JsonElement live, JsonElement candidate,
        CancellationToken ct, bool preservePermissions = false)
    {
        // The permission result must not reveal whether a removed role has direct assignments.
        var removesRole = Model(live).Roles.Keys.Except(Model(candidate).Roles.Keys).Any();
        var changesMappings = !JsonElement.DeepEquals(live.GetProperty("claimMappings"), candidate.GetProperty("claimMappings"));
        if ((removesRole || changesMappings) &&
            (preservePermissions || !await access.HasWorkspaceActionAsync(workspaceId, live, "assignRoles", ct)))
            throw new WorkspaceProblemException(403, "forbidden", preservePermissions
                ? "Keep roles and claim mappings unchanged."
                : "Removing roles or changing claim mappings requires role-assignment permission.");
        if (!preservePermissions && await access.HasWorkspaceActionAsync(workspaceId, live, "manageRoles", ct)) return;
        if (!JsonElement.DeepEquals(live.GetProperty("roles"), candidate.GetProperty("roles")) ||
            ChangesFieldAccess(live, candidate))
            throw new WorkspaceProblemException(403, "forbidden", preservePermissions
                ? "Keep role permissions and access restrictions unchanged."
                : "Changing role permissions requires role-management permission.");
    }

    public IReadOnlyList<DefinitionIssue> CheckMappings(WorkspaceDefinition live, WorkspaceDefinition candidate,
        IReadOnlyList<StateMapping> mappings)
    {
        var issues = new List<DefinitionIssue>();
        var sources = new HashSet<(string, string?)>();
        for (var i = 0; i < mappings.Count; i++)
        {
            var mapping = mappings[i];
            var current = live.DocumentTypes.GetValueOrDefault(mapping.TypeId);
            var next = candidate.DocumentTypes.GetValueOrDefault(mapping.TypeId)?.Workflow;
            var validSource = mapping.From is null
                ? current is { Workflow: null } && mapping.To == next?.InitialState
                : current?.Workflow?.States.ContainsKey(mapping.From) == true && mapping.From != mapping.To;
            if (!validSource || next?.States.ContainsKey(mapping.To) != true || !sources.Add((mapping.TypeId, mapping.From)))
                issues.Add(new DefinitionIssue("invalid_mapping", $"/mappings/{i}",
                    "Map a live state once to a different proposed state. A null source can map only to the initial state of a first workflow."));
        }

        return issues;
    }

    private static bool ChangesFieldAccess(JsonElement live, JsonElement candidate)
    {
        var original = Model(live);
        var next = Model(candidate);
        foreach (var (typeId, type) in next.DocumentTypes)
        {
            original.DocumentTypes.TryGetValue(typeId, out var oldType);
            var oldBindings = AccessConditions(original, typeId);
            var newBindings = AccessConditions(next, typeId);
            if (!oldBindings.SetEquals(newBindings)) return true;
            foreach (var binding in newBindings)
            {
                var before = oldType!.Conditions[binding.Condition];
                var after = type.Conditions[binding.Condition];
                if (before.Field != after.Field || before.Operator != after.Operator || before.Actor != after.Actor ||
                    (before.Actor is null && !JsonElement.DeepEquals(before.Value, after.Value))) return true;
            }

            if (!(oldType?.HistoricalStates ?? []).ToHashSet().SetEquals(type.HistoricalStates)) return true;
            if ((oldType?.ActionStates.Count ?? 0) != type.ActionStates.Count || type.ActionStates.Any(pair =>
                    oldType is null || !oldType.ActionStates.TryGetValue(pair.Key, out var states) ||
                    !states.ToHashSet().SetEquals(pair.Value))) return true;
            foreach (var (fieldId, field) in type.Fields)
            {
                var oldField = oldType?.Fields.GetValueOrDefault(fieldId);
                if (field.ShowRestrictedIds != (oldField?.ShowRestrictedIds ?? false)) return true;
                var oldRoles = oldField?.ReadRoles ?? [];
                if (!(oldField?.EditRoles ?? []).ToHashSet().SetEquals(field.EditRoles) ||
                    !(oldField?.ReadStates ?? []).ToHashSet().SetEquals(field.ReadStates) ||
                    !(oldField?.EditStates ?? []).ToHashSet().SetEquals(field.EditStates)) return true;
                if (!oldRoles.ToHashSet(StringComparer.Ordinal).SetEquals(field.ReadRoles)) return true;
            }
        }

        return false;
    }

    private static HashSet<(string Use, string Target, string Condition)> AccessConditions(
        WorkspaceDefinition definition, string typeId)
    {
        HashSet<(string, string, string)> uses = [];
        if (!definition.DocumentTypes.TryGetValue(typeId, out var type)) return uses;
        foreach (var (field, rule) in type.Fields)
            if (rule.EditWhen is { } condition)
                uses.Add(("edit", field, condition));
        if (type.Workflow is { } workflow)
            foreach (var (transition, rule) in workflow.Transitions)
                if (rule.RunWhen is { } condition)
                    uses.Add(("run", transition, condition));
        // Role bindings themselves are checked separately. Include their predicates so an edit to
        // a shared expression cannot change a grant without manageRoles.
        foreach (var role in definition.Roles.Values)
            if (role.Documents.TryGetValue(typeId, out var grant))
            {
                foreach (var read in grant.ReadWhen)
                    if (read.Condition is { } id)
                        uses.Add(("read", "", id));
                foreach (var (transition, condition) in grant.ConditionalTransitions)
                    uses.Add(("grant", transition, condition));
            }

        return uses;
    }

    private static WorkspaceDefinition Model(JsonElement definition)
    {
        return definition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
    }
}
