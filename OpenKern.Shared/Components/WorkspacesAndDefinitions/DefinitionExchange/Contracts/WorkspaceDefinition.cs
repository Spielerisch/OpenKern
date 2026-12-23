using System.Diagnostics.CodeAnalysis;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

// Source-generated JSON readers also invoke init accessors for omitted optional members.
// Keep collection defaults when a portable definition omits them.
public sealed record WorkspaceDefinition(
    string Label,
    IReadOnlyDictionary<string, DocumentTypeDefinition> DocumentTypes,
    IReadOnlyDictionary<string, RoleDefinition> Roles,
    IReadOnlyList<ClaimMapping> ClaimMappings)
{
    public string? DefaultLanguage { get; init; }
    public WorkspaceAppearance? Appearance { get; init; }

    [AllowNull]
    public IReadOnlyDictionary<string, WorkspaceLabels> Translations
    {
        get;
        init => field = value ?? field;
    } = new Dictionary<string, WorkspaceLabels>();

    [AllowNull]
    public IReadOnlyDictionary<string, SharedViewDefinition> Views
    {
        get;
        init => field = value ?? field;
    } = new Dictionary<string, SharedViewDefinition>();
}

public sealed record DocumentTypeDefinition(string Label, IReadOnlyDictionary<string, FieldDefinition> Fields)
{
    [AllowNull]
    public IReadOnlyDictionary<string, SavedCondition> Conditions
    {
        get;
        init => field = value ?? field;
    } = new Dictionary<string, SavedCondition>();

    public string? DisplayField { get; init; }
    public string? NumberPrefix { get; init; }

    [AllowNull]
    public IReadOnlyList<string> SearchFields
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public IReadOnlyList<IReadOnlyList<string>> Unique
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public IReadOnlyList<FieldComparisonRule> FieldRules
    {
        get;
        init => field = value ?? field;
    } = [];

    public bool UniqueActiveOnly { get; init; }

    [AllowNull]
    public IReadOnlyList<string> CreationNotifications
    {
        get;
        init => field = value ?? field;
    } = [];

    public WorkflowDefinition? Workflow { get; init; }

    [AllowNull]
    public IReadOnlyList<string> HistoricalStates
    {
        get;
        init => field = value ?? field;
    } = [];

    public static bool UsesArchiveState(string action) =>
        action is "read" or "readHistory" or "restore" or "redactArchived" or "deleteArchived";

    [AllowNull]
    public IReadOnlyDictionary<string, string[]> ActionStates
    {
        get;
        init => field = value ?? field;
    } = new Dictionary<string, string[]>();
}

public sealed record FieldDefinition(string Label, string Type)
{
    public string? EditWhen { get; init; }
    public string? TargetType { get; init; }
    public string? OnTargetDelete { get; init; }
    public bool Multiple { get; init; }
    public bool ShowRestrictedIds { get; init; }

    [AllowNull]
    public IReadOnlyList<string> EligibleStates
    {
        get;
        init => field = value ?? field;
    } = [];

    public bool Required { get; init; }

    [AllowNull]
    public IReadOnlyList<string> ReadRoles
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public IReadOnlyList<string> ReadStates
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public IReadOnlyList<string> EditStates
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public IReadOnlyList<string> EditRoles
    {
        get;
        init => field = value ?? field;
    } = [];
}

public sealed record WorkflowDefinition(
    string InitialState,
    IReadOnlyDictionary<string, string> States,
    IReadOnlyDictionary<string, TransitionDefinition> Transitions)
{
    [AllowNull]
    public IReadOnlyList<string> StateOrder
    {
        get;
        init => field = value ?? field;
    } = [];
}

public sealed record FieldComparisonRule(string Field, string Operator, string OtherField);

public sealed record TransitionDefinition(string Label, string From, string To)
{
    public string? RunWhen { get; init; }

    [AllowNull]
    public IReadOnlyDictionary<string, string> RequiredFieldsWhen
    {
        get;
        init => field = value ?? field;
    } = new Dictionary<string, string>();

    [AllowNull]
    public IReadOnlyList<string> RequiredFields
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public IReadOnlyList<string> Checks
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public IReadOnlyList<string> Notifications
    {
        get;
        init => field = value ?? field;
    } = [];

    public double? TimeoutSeconds { get; init; }
}

public sealed record RoleDefinition
{
    [AllowNull]
    public IReadOnlyList<string> WorkspaceActions
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public IReadOnlyDictionary<string, DocumentGrantDefinition> Documents
    {
        get;
        init => field = value ?? field;
    } =
        new Dictionary<string, DocumentGrantDefinition>();
}

public sealed record DocumentGrantDefinition
{
    [AllowNull]
    public IReadOnlyDictionary<string, string> ConditionalTransitions
    {
        get;
        init => field = value ?? field;
    } = new Dictionary<string, string>();

    [AllowNull]
    public IReadOnlyList<string> Actions
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public IReadOnlyList<string> Transitions
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public IReadOnlyList<ReadCondition> ReadWhen
    {
        get;
        init => field = value ?? field;
    } = [];
}

public sealed record ReadCondition(bool Creator, string? AssigneeField, string[]? States)
{
    public string? Condition { get; init; }
}

public sealed record ClaimMapping(string Claim, string Value, string Role);
