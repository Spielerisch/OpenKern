using System.ComponentModel.DataAnnotations;

namespace OpenKern.Components.QueriesAndExport.Exports.Contracts;

public sealed class ExportViewRequest
{
    [DisplayFormat(ConvertEmptyStringToNull = false)]
    [MinLength(1)]
    public required string ViewId { get; init; }

    public string? Text { get; init; }
    public string? SortDirection { get; init; }
    public string Scope { get; init; } = "active";
}