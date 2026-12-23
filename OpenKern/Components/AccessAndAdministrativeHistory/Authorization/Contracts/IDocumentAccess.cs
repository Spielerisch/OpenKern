using System.Text.Json;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

internal sealed record CallerWorkspace(Guid WorkspaceId, WorkspaceDefinition Definition, string[] Actions);

internal interface IDocumentAccess
{
    Task<List<CallerWorkspace>> CallerWorkspacesAsync(CancellationToken ct);
    Task<bool> CanDiscoverAsync(Guid workspaceId, DocumentAuthority reader, CancellationToken ct);
    Task<DocumentAuthority> ForCallerAsync(Guid workspaceId, CancellationToken ct);
    Task<DocumentAuthority> ForQueryAsync(Guid workspaceId, CancellationToken ct);
    Task<DocumentAuthority> ResolveReferencesAsync(DocumentAuthority reader, IReadOnlySet<Guid> candidates,
        CancellationToken ct);
    Task<DocumentAuthority> ForActorAsync(Guid workspaceId, ActorIdentity actor, CancellationToken ct);
    Task TrackCallerAsync(Guid workspaceId, DocumentAuthority authority, CancellationToken ct);
}

internal sealed partial record DocumentAuthority(
    ActorIdentity Actor,
    WorkspaceDefinition Definition,
    IReadOnlySet<string> Roles,
    IReadOnlySet<Guid> DirectReads)
{
    public bool HasWorkspaceRole => Roles.Count > 0;
    public bool HasWorkspaceAccess => Roles.Count > 0 || DirectReads.Count > 0;
    public bool AdministersData { get; } = Roles.Any(role =>
        Definition.Roles[role].WorkspaceActions.Contains(DataAdministration.WorkspaceAction));

    public IReadOnlyList<string> FieldReadStates(FieldDefinition field) => AdministersData ? [] : field.ReadStates;

    public string[]? ActionStates(DocumentTypeDefinition type, string action) =>
        AdministersData && DataAdministration.Covers(action) ? null : type.ActionStates.GetValueOrDefault(action);

    public bool CanReadState(DocumentTypeDefinition type, string state) =>
        ActionStates(type, "read") is not { } allowed || allowed.Contains(state, StringComparer.Ordinal);

    internal IReadOnlyDictionary<string, IReadOnlySet<Guid>> ReadScopes { get; init; } =
        new Dictionary<string, IReadOnlySet<Guid>>();

    // Collection reads compose these restrictions in SQL. Only page-local references
    // are resolved into ReadScopes before projecting individual values.
    internal IReadOnlyDictionary<string, IQueryable<BusinessDocument>> ReadQueries { get; init; } =
        new Dictionary<string, IQueryable<BusinessDocument>>();

    private bool Bound { get; init; }
    private string? State { get; init; }
    private JsonElement Fields { get; init; }

    private IReadOnlyDictionary<(string TypeId, string FieldId), RetiredFieldInfo>? Retired { get; init; }

    // A null set means type-wide read. Otherwise only the individually granted IDs are visible.
    public IReadOnlySet<Guid>? ReadableDocumentIds(string typeId)
    {
        if (ReadScopes.TryGetValue(typeId, out var ids)) return ids;
        if (ReadQueries.ContainsKey(typeId)) return EmptyIds;
        return HasTypeGrant(typeId, "read") ? null : DirectReads;
    }

    private static readonly IReadOnlySet<Guid> EmptyIds = new HashSet<Guid>();

    public DocumentAuthority ForState(string? state)
    {
        return this with { Bound = true, State = state };
    }

    public DocumentAuthority ForRecord(string? state, JsonElement fields)
    {
        return this with { Bound = true, State = state, Fields = fields };
    }

    public bool CanReadDocument(string typeId, Guid id)
    {
        return ReadableDocumentIds(typeId)?.Contains(id) ?? true;
    }

    public bool CanAct(string typeId, string action)
    {
        return HasTypeGrant(typeId, action) &&
               (!Bound || ActionStates(Definition.DocumentTypes[typeId], action) is not { } allowed
                       || State is not null && allowed.Contains(State, StringComparer.Ordinal));
    }

    internal bool HasTypeGrant(string typeId, string action)
    {
        return (AdministersData && DataAdministration.Covers(action) && Definition.DocumentTypes.ContainsKey(typeId))
               || Grants(typeId).Any(grant => grant.Actions.Contains(action, StringComparer.Ordinal));
    }

    internal IEnumerable<ReadCondition> ConditionalReads(string typeId)
    {
        return Grants(typeId).SelectMany(g => g.ReadWhen);
    }

    public bool CanReadBackfill(string typeId, DocumentTypeDefinition proposed, FieldBackfill fill)
    {
        if (fill.SourceFieldId is { } source)
        {
            var canReadSource = Fields.ValueKind == JsonValueKind.Object && Fields.TryGetProperty(source, out var original)
                ? CanReadValue(typeId, source, original) : CanReadField(typeId, source);
            if (!canReadSource) return false;
        }
        if (Definition.DocumentTypes[typeId].Fields.ContainsKey(fill.FieldId))
            return fill.Value.ValueKind == JsonValueKind.Undefined ? CanReadField(typeId, fill.FieldId)
                : CanReadValue(typeId, fill.FieldId, fill.Value);

        // A newly introduced field has no live grants. Evaluate its restrictions against current roles and data.
        var field = proposed.Fields[fill.FieldId];
        return AdministersData || (field.ReadRoles.Count == 0 || field.ReadRoles.Any(Roles.Contains)) && StateAllowed(field.ReadStates)
            && (field.TargetType is null || ReferenceIds.Read(fill.Value).All(id => CanReadDocument(field.TargetType, id)));
    }

    public bool CanWriteBackfill(string typeId, DocumentTypeDefinition proposed, string fieldId)
    {
        if (!CanAct(typeId, "edit")) return false;
        if (Definition.DocumentTypes[typeId].Fields.ContainsKey(fieldId)) return CanEditField(typeId, fieldId);
        var field = proposed.Fields[fieldId];
        return AdministersData || (field.EditRoles.Count == 0 || field.EditRoles.Any(Roles.Contains)) && StateAllowed(field.EditStates)
            && (field.EditWhen is null || proposed.Conditions[field.EditWhen].Matches(Fields, Actor.Subject));
    }

    public bool CanExplainBackfillEditDenial(string typeId, DocumentTypeDefinition proposed, string fieldId)
    {
        if (!CanAct(typeId, "edit")) return true;
        var live = Definition.DocumentTypes[typeId];
        var policy = live.Fields.ContainsKey(fieldId) ? live : proposed;
        if (policy.Fields[fieldId].EditWhen is not { } condition) return true;
        var input = policy.Conditions[condition].Field;
        return Fields.TryGetProperty(input, out var value)
            ? CanReadValue(typeId, input, value)
            : CanReadField(typeId, input);
    }

    public bool HasFieldEditRole(FieldDefinition rule) =>
        AdministersData || rule.EditRoles.Count == 0 || rule.EditRoles.Any(Roles.Contains);

    public bool CanEditField(string typeId, string field)
    {
        return Definition.DocumentTypes[typeId].Fields.TryGetValue(field, out var rule)
               && (AdministersData || HasFieldEditRole(rule) && StateAllowed(rule.EditStates) &&
                   Matches(typeId, rule.EditWhen));
    }

    private bool StateAllowed(IReadOnlyList<string> states)
    {
        return states.Count == 0 || !Bound || State is not null && states.Contains(State);
    }

    public bool CanTransition(string typeId, string transition)
    {
        return Definition.DocumentTypes[typeId].Workflow?.Transitions.TryGetValue(transition, out var action) == true
               && Matches(typeId, action.RunWhen) && Grants(typeId).Any(grant =>
                   grant.Transitions.Contains(transition, StringComparer.Ordinal) ||
                   grant.ConditionalTransitions.TryGetValue(transition, out var condition) &&
                   Matches(typeId, condition));
    }

    private bool Matches(string typeId, string? condition)
    {
        return condition is null ||
               Definition.DocumentTypes[typeId].Conditions[condition].Matches(Fields, Actor.Subject);
    }

    public DocumentAuthority WithHistoricalPolicies(IReadOnlyList<RetiredFieldInfo> fields)
    {
        return this with { Retired = fields.ToDictionary(f => (f.TypeId, f.FieldId)) };
    }

    public bool CanSeeField(string typeId, string field)
    {
        return CanSeeField(typeId, field, false, out _);
    }

    public bool CanReadField(string typeId, string field)
    {
        return CanSeeField(typeId, field, false, out var target) &&
               (target is null || ReadableDocumentIds(target) is null);
    }

    public bool CanReadValue(string typeId, string field, JsonElement? value)
    {
        return CanReadValue(typeId, field, value, false);
    }

    public bool CanSeeHistoricalField(string typeId, string field)
    {
        return CanSeeField(typeId, field, true, out _);
    }

    public string? VisibleReferenceTargetType(string typeId, string field)
    {
        return CanSeeField(typeId, field, true, out var target) ? target : null;
    }

    public bool CanReadHistoricalValue(string typeId, string field, JsonElement? value)
    {
        return CanReadValue(typeId, field, value, true);
    }

    private bool CanSeeField(string typeId, string field, bool historical, out string? target)
    {
        target = null;
        if (!Definition.DocumentTypes.TryGetValue(typeId, out var type)) return false;
        if (type.Fields.TryGetValue(field, out var rule))
        {
            target = rule.TargetType;
            return AdministersData || (rule.ReadRoles.Count == 0 || rule.ReadRoles.Any(Roles.Contains)) && StateAllowed(rule.ReadStates);
        }

        if (!historical || Retired is null || !Retired.TryGetValue((typeId, field), out var prior) ||
            prior.PurgedAt.HasValue)
            return false;
        target = prior.TargetType;
        return AdministersData || (prior.ReadRoles.Length == 0 || prior.ReadRoles.Any(Roles.Contains)) && StateAllowed(prior.ReadStates);
    }

    private bool CanReadValue(string typeId, string field, JsonElement? value, bool historical)
    {
        if (!CanSeeField(typeId, field, historical, out var target)) return false;
        if (target is null || ReadableDocumentIds(target) is null) return true;
        try
        {
            if (value is { ValueKind: JsonValueKind.Array } multiple)
                return multiple.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String &&
                                                             Guid.TryParse(item.GetString(), out var linked)
                                                             && CanReadDocument(target, linked));
            return value is { ValueKind: JsonValueKind.String } reference && Guid.TryParse(reference.GetString(),
                                                                              out var id)
                                                                          && CanReadDocument(target, id);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private IEnumerable<DocumentGrantDefinition> Grants(string typeId)
    {
        foreach (var role in Roles)
            if (Definition.Roles[role].Documents.TryGetValue(typeId, out var grant))
                yield return grant;
    }
}
