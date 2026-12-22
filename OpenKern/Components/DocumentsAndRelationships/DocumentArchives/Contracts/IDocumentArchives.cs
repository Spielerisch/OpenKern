using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentArchives.Contracts;

internal interface IDocumentArchives
{
    Task PurgeFieldAsync(Guid workspaceId, string typeId, string fieldId, CancellationToken ct);

    Task<ArchiveSnapshot> RedactAsync(Guid workspaceId, Guid documentId, long revision, string fieldId,
        CancellationToken ct);

    Task DeleteAsync(Guid workspaceId, Guid documentId, CancellationToken ct);

    void Capture(Guid workspaceId, Guid documentId, long revision, string? state, JsonElement fields,
        DocumentTypeDefinition type);

    Task<ArchiveSnapshot> GetAsync(Guid workspaceId, Guid documentId, long revision, CancellationToken ct);
    Task<Dictionary<Guid, ArchiveSnapshot>> LatestAsync(Guid workspaceId, Guid[] documentIds, CancellationToken ct);

    Task<Dictionary<long, ArchiveLabels>> GetLabelsAsync(Guid workspaceId, Guid documentId, long[] revisions,
        CancellationToken ct);
}

internal sealed record ArchiveSnapshot(string? State, JsonElement Fields, ArchiveLabels Labels);

internal sealed record ArchiveLabels(string? StateLabel, JsonElement FieldLabels)
{
    public IReadOnlyDictionary<string, string> VisibleFields(string typeId, JsonElement fields,
        DocumentAuthority reader)
    {
        return FieldLabels.EnumerateObject().Where(p => fields.TryGetProperty(p.Name, out var value)
                ? reader.TryProjectValue(typeId, p.Name, value, out _, true)
                : reader.CanReadHistoricalValue(typeId, p.Name, null))
            .ToDictionary(p => p.Name, p => p.Value.GetString()!);
    }
}