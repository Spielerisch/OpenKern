using OpenKern.Components.WorkspacesAndDefinitions.Themes.Contracts;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.QueriesAndExport.Views.Contracts;

public sealed record ViewPage(IReadOnlyList<DocumentView> Items, long Total)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SharedViewLabels? Labels { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkspaceAppearance? Appearance { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ViewPresentation? Presentation { get; init; }
}

public sealed record ViewPresentation(
    string Label,
    string TypeId,
    string TypeLabel,
    IReadOnlyList<ReadableField> Columns,
    IReadOnlyDictionary<string, ReadableField> Card,
    IReadOnlyList<BoardLane> Lanes,
    ViewSort Sort,
    string SortLabel,
    string? FilterMatch,
    IReadOnlyList<ViewFilterTerm> Filters,
    long? GroupCount,
    IReadOnlyDictionary<Guid, string> ReferenceLabels)
{
    public bool CanExport { get; init; }
    public IReadOnlyList<ViewFilterGroup> FilterGroups { get; init; } = [];
}

public sealed record ViewFilterGroup(string Match, IReadOnlyList<ViewFilterTerm> Conditions,
    IReadOnlyList<ViewFilterGroup> Groups)
{
    public ViewFilter ToFilter() => new(Match, Conditions.Select(c =>
        new ViewCondition(c.Field, c.System, c.Operator, c.Value ?? default) { Actor = c.Actor, Measure = c.Measure }).ToArray())
    {
        Groups = Groups.Count == 0 ? null : Groups.Select(g => g.ToFilter()).ToArray()
    };
}

public sealed record BoardLane(string StateId, string Label, long Count, ElementAppearance? Appearance);

public sealed record ViewFilterTerm(
    string? Field,
    string? System,
    string Label,
    string Operator,
    string? Actor,
    JsonElement? Value)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Measure { get; init; }
}

public sealed record SharedViewLabels(string View, DocumentTypeLabels DocumentType);

public sealed record WorkspaceCatalog(bool CanCreateWorkspace, IReadOnlyList<WorkspaceEntry> Workspaces)
{
    public bool CanManageConnections { get; init; }
    public bool CanManageTheme { get; init; }
    public string? Issuer { get; init; }
    public string? Subject { get; init; }
}

public sealed record WorkspaceEntry(
    Guid WorkspaceId,
    string Label,
    ElementAppearance? Appearance,
    string[] WorkspaceActions)
{
    public ThemePalette? Theme { get; init; }
}

public sealed record SharedViewEntry(string ViewId, string Label, string TypeId, ElementAppearance? Appearance);