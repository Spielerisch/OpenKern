using System.Diagnostics.CodeAnalysis;
using OpenKern.Components.WorkspacesAndDefinitions.Themes.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

public sealed record ElementAppearance(string? Color, string? Icon);

public sealed record WorkspaceAppearance
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ThemePalette? Theme { get; init; }
    public ElementAppearance? Workspace { get; init; }

    [AllowNull]
    public Dictionary<string, ElementAppearance> DocumentTypes
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public Dictionary<string, Dictionary<string, ElementAppearance>> States
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public Dictionary<string, ElementAppearance> People
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public Dictionary<string, ElementAppearance> Records
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public Dictionary<string, ElementAppearance> Navigation
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public Dictionary<string, ElementAppearance> Layouts
    {
        get;
        init => field = value ?? field;
    } = [];

    [AllowNull]
    public Dictionary<string, ElementAppearance> Badges
    {
        get;
        init => field = value ?? field;
    } = [];
}