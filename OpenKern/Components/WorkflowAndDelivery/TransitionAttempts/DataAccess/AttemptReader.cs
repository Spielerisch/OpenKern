using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.DataAccess;

internal sealed record AttemptDocument(string TypeId, string? State, JsonElement Fields);
internal sealed record AttemptDocumentState(string TypeId, string? State);

internal interface IAttemptReader
{
    Task<AttemptDocument?> DocumentAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
    Task<AttemptDocumentState?> DocumentStateAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
    Task<string?> CurrentStateAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
    Task<TransitionAttempt?> PendingAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
    Task<List<TransitionAttempt>> HistoryAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
    Task<TransitionAttempt?> FindAsync(Guid workspaceId, Guid documentId, Guid attemptId, CancellationToken ct);
}

internal sealed class AttemptReader(OpenKernDbContext db) : IAttemptReader
{
    private IQueryable<BusinessDocument> Document(Guid workspaceId, Guid documentId) =>
        db.Read<BusinessDocument>().Where(d => d.WorkspaceId == workspaceId && d.DocumentId == documentId);

    public Task<AttemptDocument?> DocumentAsync(Guid workspaceId, Guid documentId, CancellationToken ct) =>
        Document(workspaceId, documentId).Select(d => new AttemptDocument(d.TypeId, d.State, d.Fields))
            .SingleOrDefaultAsync(ct);

    public Task<AttemptDocumentState?> DocumentStateAsync(Guid workspaceId, Guid documentId, CancellationToken ct) =>
        Document(workspaceId, documentId).Select(d => new AttemptDocumentState(d.TypeId, d.State)).SingleOrDefaultAsync(ct);

    public Task<string?> CurrentStateAsync(Guid workspaceId, Guid documentId, CancellationToken ct) =>
        Document(workspaceId, documentId).Select(d => d.State).SingleAsync(ct);

    private IQueryable<TransitionAttempt> Attempts(Guid workspaceId, Guid documentId) =>
        db.Read<TransitionAttempt>().Where(a => a.WorkspaceId == workspaceId && a.DocumentId == documentId);

    public Task<TransitionAttempt?> PendingAsync(Guid workspaceId, Guid documentId, CancellationToken ct) =>
        Attempts(workspaceId, documentId).SingleOrDefaultAsync(a => a.Status == "pending", ct);

    public Task<List<TransitionAttempt>> HistoryAsync(Guid workspaceId, Guid documentId, CancellationToken ct) =>
        Attempts(workspaceId, documentId).OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).ToListAsync(ct);

    public Task<TransitionAttempt?> FindAsync(Guid workspaceId, Guid documentId, Guid attemptId, CancellationToken ct) =>
        Attempts(workspaceId, documentId).SingleOrDefaultAsync(a => a.Id == attemptId, ct);
}
