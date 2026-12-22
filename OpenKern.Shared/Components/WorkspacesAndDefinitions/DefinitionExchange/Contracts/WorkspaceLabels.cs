using System.Diagnostics.CodeAnalysis;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

public sealed record WorkspaceLabels
{
    public string? Label { get; init; }

    [AllowNull]
    public IReadOnlyDictionary<string, string> Views
    {
        get;
        init => field = value ?? field;
    } = new Dictionary<string, string>();

    [AllowNull]
    public IReadOnlyDictionary<string, string> Roles
    {
        get;
        init => field = value ?? field;
    } = new Dictionary<string, string>();

    [AllowNull]
    public IReadOnlyDictionary<string, DocumentTypeLabels> DocumentTypes
    {
        get;
        init => field = value ?? field;
    } = new Dictionary<string, DocumentTypeLabels>();
}

public sealed record DocumentTypeLabels
{
    public string? Label { get; init; }

    [AllowNull]
    public IReadOnlyDictionary<string, string> Fields
    {
        get;
        init => field = value ?? field;
    } = new Dictionary<string, string>();

    [AllowNull]
    public IReadOnlyDictionary<string, string> States
    {
        get;
        init => field = value ?? field;
    } = new Dictionary<string, string>();

    [AllowNull]
    public IReadOnlyDictionary<string, string> Transitions
    {
        get;
        init => field = value ?? field;
    } = new Dictionary<string, string>();
}