using System.Text.Json;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Data;

internal sealed class BusinessDocument
{
    public Guid WorkspaceId { get; init; }
    public Guid DocumentId { get; init; }
    public required string TypeId { get; init; }
    public string? Number { get; init; }
    public string? State { get; set; }
    public bool Archived { get; set; }
    public long Revision { get; set; }

    public JsonElement Fields { get; set; }

    // A pending check also writes this row, so competing commands retry under a fresh snapshot.
    public long WriteFence { get; set; }
}