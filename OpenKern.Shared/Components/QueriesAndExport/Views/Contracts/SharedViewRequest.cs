using System.ComponentModel.DataAnnotations;

namespace OpenKern.Components.QueriesAndExport.Views.Contracts;

public sealed class SharedViewRequest
{
    public string? Text { get; init; }
    public string? Language { get; init; }
    public string? SortDirection { get; init; }

    [DisplayFormat(ConvertEmptyStringToNull = false)]
    [MinLength(1)]
    public required string ViewId { get; init; }

    public string Scope { get; init; } = "active";
    public int Offset { get; init; }
    public int Limit { get; init; } = 50;
}