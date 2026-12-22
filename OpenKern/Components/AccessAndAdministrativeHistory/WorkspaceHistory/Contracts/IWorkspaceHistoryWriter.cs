using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;

namespace OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;

internal interface IWorkspaceHistoryWriter
{
    void RecordRetiredAccess(Guid workspaceId, int version, RetiredFieldInfo previous, RetiredFieldInfo current);
    void RecordProvisioning(Guid workspaceId, Guid proposalId, int version, ActorIdentity actor, bool activated);
    void RecordDeliveryOperation(Guid workspaceId, int version, string action, Guid? documentId, DeliveryAudit details);

    void RecordRoleAssignment(Guid workspaceId, int version, RoleAssignment assignment, bool grant,
        Guid? proposalId = null);

    void RecordRecovery(Guid workspaceId, int version, string roleId);
    void RecordDocumentGrant(Guid workspaceId, int version, Guid documentId, ActorIdentity grantee, bool grant);
    void RecordActivation(Guid workspaceId, Guid proposalId, int version);

    void RecordArchivedErasure(Guid workspaceId, int version, Guid documentId, string typeId, string? number,
        string? fieldId);

    void RecordRoleChange(Guid workspaceId, Guid proposalId, int version, bool assignments);

    void RecordFieldAction(Guid workspaceId, int version, string typeId, string fieldId, string action,
        Guid? proposalId = null, Guid? purgeRequestId = null);
}

internal sealed record DeliveryAudit(
    string Destination,
    Guid? DeliveryId = null,
    long? Revision = null,
    string? Reason = null,
    string? TargetProfile = null);