namespace OpenKern.Components.QueriesAndExport.Search.Contracts;

public sealed record DocumentMatch(
    Guid DocumentId,
    string TypeId,
    string? Number,
    string? State,
    long Revision,
    bool Archived,
    string? Field = null,
    string? Excerpt = null)
{
    public string? Label { get; init; }
    public string? FieldLabel { get; init; }
}

public sealed record SearchPage(IReadOnlyList<DocumentMatch> Items, long Total);