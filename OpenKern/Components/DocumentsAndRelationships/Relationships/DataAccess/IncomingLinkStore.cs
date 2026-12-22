using Microsoft.EntityFrameworkCore;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.Relationships.DataAccess;

internal sealed class IncomingLinkStore(OpenKernDbContext db)
{
    public Task<BusinessDocument?> TargetAsync(Guid workspace, Guid id, CancellationToken ct)
    {
        return db.Read<BusinessDocument>()
            .SingleOrDefaultAsync(d => d.WorkspaceId == workspace && d.DocumentId == id, ct);
    }

    public Task<bool> TargetExistsAsync(Guid workspaceId, string targetType, Guid targetId, CancellationToken ct)
    {
        return db.Read<BusinessDocument>()
            .AnyAsync(d => d.WorkspaceId == workspaceId && d.TypeId == targetType && d.DocumentId == targetId, ct);
    }

    public async Task<IncomingDocumentPage> ListAsync(Guid workspaceId, Guid targetId, string ownerType, string field,
        IReadOnlySet<Guid>? readableIds, IReadOnlyList<string> readStates, int offset, int limit, CancellationToken ct,
        bool candidates = false, IQueryable<Guid>? matches = null)
    {
        // Missing optional fields are non-members. Do not fetch or replace the other target IDs.
        var owners = db.Set<BusinessDocument>().FromSqlInterpolated($"""
            SELECT * FROM documents WHERE workspace_id = {workspaceId} AND type_id = {ownerType}
                AND NOT archived AND COALESCE(fields -> {field}::text @> to_jsonb({targetId}::uuid), false) = {!candidates}
            """).AsNoTracking();
        if (matches is not null) owners = owners.Where(d => matches.Contains(d.DocumentId));
        if (readStates.Count > 0) owners = owners.Where(d => d.State != null && readStates.Contains(d.State));
        if (readableIds is not null)
        {
            var ids = readableIds.ToArray();
            owners = owners.Where(d => ids.Contains(d.DocumentId));
        }

        var total = await owners.LongCountAsync(ct);
        var items = await owners.OrderBy(d => d.DocumentId).Skip(offset).Take(limit)
            .Select(d => new LinkedDocument(d.DocumentId, d.Number, d.State, d.Revision)).ToListAsync(ct);
        return new IncomingDocumentPage(items, total);
    }

    public async Task<BusinessDocument> OwnerAsync(Guid workspaceId, string typeId, Guid id, CancellationToken ct)
    {
        return await db.Read<BusinessDocument>()
                   .SingleOrDefaultAsync(d => d.WorkspaceId == workspaceId && d.TypeId == typeId && d.DocumentId == id,
                       ct)
               ?? throw new WorkspaceProblemException(404, "document_not_found", "The owning document was not found.");
    }
}