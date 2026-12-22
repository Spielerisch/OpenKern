using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.DataAccess;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.Business;

internal sealed class DocumentReadGrants(SerializableWrite transaction) : IDocumentReadGrants
{
    public Task SetAsync(Guid workspaceId, Guid documentId, ActorIdentity grantee, bool grant, CancellationToken ct)
    {
        return transaction.RunAsync<DocumentReadGrantWriter, bool>(
            (writer, token) => writer.SetAsync(workspaceId, documentId, grantee, grant, token), ct);
    }
}

internal sealed class DocumentReadGrantWriter(
    IDocumentGrantStore store,
    IDefinitionVersions versions,
    IWorkspaceHistoryWriter history,
    IWorkspaceAccess access) : IDocumentGrantErasure
{
    public Task RemoveAllAsync(Guid workspaceId, Guid documentId, CancellationToken ct)
    {
        return store.RemoveAllAsync(workspaceId, documentId, ct);
    }

    public async Task<bool> SetAsync(Guid workspaceId, Guid documentId, ActorIdentity grantee, bool grant,
        CancellationToken ct)
    {
        var active = await versions.GetAuthorizedAsync(workspaceId, "manageDocumentGrants", ct)
                     ?? throw new WorkspaceProblemException(409, "definition_inactive",
                         "Activate the workspace first.");
        if (grantee.Issuer != access.Issuer || string.IsNullOrWhiteSpace(grantee.Subject) ||
            grantee.Subject.Contains('\0'))
            throw new WorkspaceProblemException(422, "invalid_grantee",
                "Supply a subject from the installation's trusted issuer.");
        if (!await store.DocumentExistsAsync(workspaceId, documentId, ct))
            throw new WorkspaceProblemException(404, "document_not_found", "The document was not found.");
        var changed = grant
            ? await store.GrantAsync(workspaceId, documentId, grantee, ct)
            : await store.RevokeAsync(workspaceId, documentId, grantee, ct);
        if (changed) history.RecordDocumentGrant(workspaceId, active.Version, documentId, grantee, grant);
        return changed;
    }
}