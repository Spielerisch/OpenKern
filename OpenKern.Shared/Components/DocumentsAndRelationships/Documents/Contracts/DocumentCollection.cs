using System.ComponentModel.DataAnnotations;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

public sealed record DocumentTypeEntry(string TypeId, string Label, bool CanBrowse, bool CanCreate);

public sealed record DocumentSummary(Guid DocumentId, string Label, string? Number, string? StateLabel, long Revision);

public sealed record DocumentCollection(IReadOnlyList<DocumentSummary> Items, long Total);

public sealed record ArchivedDocumentSummary(
    Guid DocumentId,
    string TypeLabel,
    string Label,
    string? Number,
    string? StateLabel,
    long Revision);

public sealed record ArchivePage(IReadOnlyList<ArchivedDocumentSummary> Items, long Total);

public sealed record DocumentRestoreForm(
    long Revision,
    IReadOnlyDictionary<string, string> States,
    string? SelectedState,
    IReadOnlyList<ReadableField> CorrectionFields);

public sealed record DocumentCreateForm(
    string Label,
    string? InitialStateLabel,
    IReadOnlyList<ReadableField> Fields,
    IReadOnlyList<string> EditableFields,
    bool HasConditionalInputs);

public sealed class DocumentCollectionRequest
{
    [DisplayFormat(ConvertEmptyStringToNull = false)]
    [MinLength(1)]
    public required string TypeId { get; set; }

    public string? Text { get; set; }
    public string? ReferenceText { get; set; }
    public string[] States { get; set; } = [];
    public int Offset { get; set; }
    public int Limit { get; set; } = 50;
    public string? Language { get; set; }
}
