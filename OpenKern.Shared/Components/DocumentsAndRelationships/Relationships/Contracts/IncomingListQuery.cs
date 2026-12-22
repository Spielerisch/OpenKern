using System.ComponentModel.DataAnnotations;

namespace OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;

public sealed class IncomingListQuery
{
    // Definition IDs are literal string keys, including whitespace.
    [DisplayFormat(ConvertEmptyStringToNull = false)]
    [MinLength(1)]
    public required string OwnerType { get; init; }

    [DisplayFormat(ConvertEmptyStringToNull = false)]
    [MinLength(1)]
    public required string Field { get; init; }

    public bool Candidates { get; init; }
    public string? Text { get; init; }
    public int Offset { get; init; }
    public int Limit { get; init; } = 50;
}