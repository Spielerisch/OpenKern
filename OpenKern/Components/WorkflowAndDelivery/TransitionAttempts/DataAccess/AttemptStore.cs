using Microsoft.EntityFrameworkCore;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.DataAccess;

internal sealed record AttemptField(Guid WorkspaceId, string FieldId, string? TypeId = null, Guid? DocumentId = null);

internal interface IAttemptStore
{
    void Add(TransitionAttempt attempt);
    Task<bool> HasPendingAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
    Task<HashSet<Guid>> PendingDocumentsAsync(Guid workspaceId, Guid[] documentIds, CancellationToken ct);
    Task<TransitionAttempt> LoadForDecisionAsync(Guid attemptId, CancellationToken ct);
    Task<TransitionAttempt?> LoadForCancellationAsync(Guid workspaceId, Guid documentId, Guid attemptId,
        CancellationToken ct);
    Task<DateTimeOffset?> NextDeadlineAsync(CancellationToken ct);
    Task<List<TransitionAttempt>> LoadDueAsync(DateTimeOffset now, CancellationToken ct);
    Task<List<TransitionAttempt>> LoadPendingAsync(Guid workspaceId, CancellationToken ct);
    Task<Guid[]> DocumentAttemptIdsAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
    Task DeleteDocumentAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
    Task<List<TransitionAttempt>> LoadPendingWithFieldAsync(AttemptField field, CancellationToken ct);
    Task RedactDeclineReasonsAsync(AttemptField field, CancellationToken ct);
}

internal sealed class AttemptStore(OpenKernDbContext db) : IAttemptStore
{
    public void Add(TransitionAttempt attempt) => db.Add(attempt);

    public Task<bool> HasPendingAsync(Guid workspaceId, Guid documentId, CancellationToken ct) =>
        db.Read<TransitionAttempt>().AnyAsync(a =>
            a.WorkspaceId == workspaceId && a.DocumentId == documentId && a.Status == "pending", ct);

    public Task<HashSet<Guid>> PendingDocumentsAsync(Guid workspaceId, Guid[] documentIds, CancellationToken ct) =>
        db.Read<TransitionAttempt>().Where(a =>
                a.WorkspaceId == workspaceId && documentIds.Contains(a.DocumentId) && a.Status == "pending")
            .Select(a => a.DocumentId).ToHashSetAsync(ct);

    public Task<TransitionAttempt> LoadForDecisionAsync(Guid attemptId, CancellationToken ct) =>
        db.Set<TransitionAttempt>().SingleAsync(a => a.Id == attemptId, ct);

    public Task<TransitionAttempt?> LoadForCancellationAsync(Guid workspaceId, Guid documentId, Guid attemptId,
        CancellationToken ct) =>
        ForDocument(workspaceId, documentId).SingleOrDefaultAsync(a => a.Id == attemptId, ct);

    public Task<DateTimeOffset?> NextDeadlineAsync(CancellationToken ct) =>
        db.Read<TransitionAttempt>().Where(a => a.Status == "pending" && a.Deadline != null)
            .MinAsync(a => a.Deadline, ct);

    public Task<List<TransitionAttempt>> LoadDueAsync(DateTimeOffset now, CancellationToken ct) =>
        db.Set<TransitionAttempt>().Where(a => a.Status == "pending" && a.Deadline <= now)
            .OrderBy(a => a.Deadline).Take(32).ToListAsync(ct);

    public Task<List<TransitionAttempt>> LoadPendingAsync(Guid workspaceId, CancellationToken ct) =>
        db.Set<TransitionAttempt>().Where(a => a.WorkspaceId == workspaceId && a.Status == "pending").ToListAsync(ct);

    private IQueryable<TransitionAttempt> ForDocument(Guid workspaceId, Guid documentId) =>
        db.Set<TransitionAttempt>().Where(a => a.WorkspaceId == workspaceId && a.DocumentId == documentId);

    public Task<Guid[]> DocumentAttemptIdsAsync(Guid workspaceId, Guid documentId, CancellationToken ct) =>
        ForDocument(workspaceId, documentId).Select(a => a.Id).ToArrayAsync(ct);

    public Task DeleteDocumentAsync(Guid workspaceId, Guid documentId, CancellationToken ct) =>
        ForDocument(workspaceId, documentId).ExecuteDeleteAsync(ct);

    private IQueryable<TransitionAttempt> ForField(AttemptField field) =>
        field.DocumentId is { } documentId
            ? ForDocument(field.WorkspaceId, documentId)
            : db.Set<TransitionAttempt>().Where(a => a.WorkspaceId == field.WorkspaceId && a.TypeId == field.TypeId);

    public Task<List<TransitionAttempt>> LoadPendingWithFieldAsync(AttemptField field, CancellationToken ct) =>
        ForField(field).Where(a => a.Status == "pending" &&
            (EF.Functions.JsonExists(a.ProposedFields!, field.FieldId) || EF.Functions.JsonExists(a.Edits!, field.FieldId)))
            .ToListAsync(ct);

    public Task RedactDeclineReasonsAsync(AttemptField field, CancellationToken ct) =>
        // Completed attempts from earlier releases have no record of the field IDs exposed to a receiver.
        ForField(field).Where(a => a.Status == "declined" &&
                (a.ProposedFieldIds == null || a.ProposedFieldIds.Contains(field.FieldId)))
            .ExecuteUpdateAsync(update => update.SetProperty(a => a.Reason, "receiver_declined"), ct);
}
