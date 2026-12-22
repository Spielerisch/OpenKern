using Microsoft.EntityFrameworkCore;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.Data;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.DataAccess;

internal interface IDocumentGrantStore
{
    Task<bool> DocumentExistsAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
    Task<bool> GrantAsync(Guid workspaceId, Guid documentId, ActorIdentity grantee, CancellationToken ct);
    Task<bool> RevokeAsync(Guid workspaceId, Guid documentId, ActorIdentity grantee, CancellationToken ct);
    Task RemoveAllAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
}

internal sealed class DocumentGrantStore(OpenKernDbContext db) : IDocumentGrantStore
{
    public Task<bool> DocumentExistsAsync(Guid workspaceId, Guid documentId, CancellationToken ct) =>
        db.Read<BusinessDocument>().AnyAsync(d => d.WorkspaceId == workspaceId && d.DocumentId == documentId, ct);

    public async Task<bool> GrantAsync(Guid workspaceId, Guid documentId, ActorIdentity grantee, CancellationToken ct) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO document_read_grants (workspace_id, document_id, issuer, subject)
            VALUES ({workspaceId}, {documentId}, {grantee.Issuer}, {grantee.Subject}) ON CONFLICT DO NOTHING
            """, ct) != 0;

    public async Task<bool> RevokeAsync(Guid workspaceId, Guid documentId, ActorIdentity grantee, CancellationToken ct) =>
        await db.Set<DocumentReadGrant>().Where(g =>
            g.WorkspaceId == workspaceId && g.DocumentId == documentId &&
            g.Issuer == grantee.Issuer && g.Subject == grantee.Subject).ExecuteDeleteAsync(ct) != 0;

    public Task RemoveAllAsync(Guid workspaceId, Guid documentId, CancellationToken ct) =>
        db.Set<DocumentReadGrant>().Where(g => g.WorkspaceId == workspaceId && g.DocumentId == documentId)
            .ExecuteDeleteAsync(ct);
}
