using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using OpenKern.Components.WorkflowAndDelivery.CheckDelivery.DataAccess;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Business;

internal sealed class CheckReader(
    ICheckStore store,
    RepeatableRead reads,
    IDocumentAccess access,
    IDeliveryDestinations destinations,
    IDeletedReferenceReads deletedReferences,
    TimeProvider clock)
    : ICheckReader
{
    public async Task<ProposedCheck> GetAsync(Guid workspaceId, Guid checkId, CancellationToken ct)
    {
        await using var snapshot = await reads.BeginAsync(ct);
        var row = await store.ReadProposalAsync(workspaceId, checkId, ct)
                  ?? throw new WorkspaceProblemException(404, "check_not_found", "The transition check was not found.");
        var authority = await access.ForCallerAsync(workspaceId, ct);
        var destination = await destinations.ResolveAsync(workspaceId, row.Destination, ct);
        authority = authority.ForState(row.SourceState);
        if (destination is null || destination.ReceiverSubject != authority.Actor.Subject ||
            (destination.ReceiverIssuer is not null && destination.ReceiverIssuer != authority.Actor.Issuer) ||
            !authority.CanReadDocument(row.TypeId, row.DocumentId))
            throw new WorkspaceProblemException(403, "forbidden", "The assigned receiver needs document read access.");
        if (row.Status != "pending" || row.Deadline <= clock.GetUtcNow())
            throw new WorkspaceProblemException(409, "attempt_finished", "The check no longer has pending values.");
        var fields = authority.ProjectFields(row.TypeId, row.ProposedFields!.Value);
        var projected = JsonSerializer.SerializeToElement(fields);
        var deleted =
            await deletedReferences.DeletedIdsForFieldsAsync(workspaceId, row.TypeId, authority, projected, ct);
        return new ProposedCheck(checkId, row.AttemptId, row.DocumentId, row.TransactionId,
            row.SourceState, row.TargetState, fields)
        {
            RestrictedReferences = authority.RestrictedReferences(row.TypeId, projected),
            DeletedReferenceIds = deleted,
            DeletedReferences = deleted?.Keys.ToArray()
        };
    }
}
