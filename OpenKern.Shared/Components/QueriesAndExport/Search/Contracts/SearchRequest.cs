using System.ComponentModel.DataAnnotations;

namespace OpenKern.Components.QueriesAndExport.Search.Contracts;

public sealed class SearchRequest
{
    [DisplayFormat(ConvertEmptyStringToNull = false)]
    [MinLength(1)]
    public required string Text { get; init; }

    [DisplayFormat(ConvertEmptyStringToNull = false)]
    [MinLength(1)]
    public string? TypeId { get; init; }

    public bool IncludeNumber { get; init; } = true;
    public string? Language { get; init; }
    public string Scope { get; init; } = "active";
    public int Offset { get; init; }
    public int Limit { get; init; } = 50;
}