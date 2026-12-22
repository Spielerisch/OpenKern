using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;

public sealed record DocumentHistoryPage(
    string RecordLabel,
    IReadOnlyList<DocumentRevision> Revisions,
    long? NextBefore,
    IReadOnlyDictionary<string, string> FieldLabels,
    IReadOnlyList<string> ReferenceFields,
    IReadOnlyDictionary<Guid, string> ReferenceLabels,
    IReadOnlyDictionary<string, string> StateLabels,
    IReadOnlyDictionary<string, string> TransitionLabels);