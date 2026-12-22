using System.Text.Json;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentArchives.Data;

internal sealed class DocumentArchive
{
    public Guid WorkspaceId { get; init; }
    public Guid DocumentId { get; init; }
    public long Revision { get; init; }
    public string? State { get; init; }
    public string? StateLabel { get; init; }
    public JsonElement Fields { get; init; }
    public JsonElement FieldLabels { get; init; }
}