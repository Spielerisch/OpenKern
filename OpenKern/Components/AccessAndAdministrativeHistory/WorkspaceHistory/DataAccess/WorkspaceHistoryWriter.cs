using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Data;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.DataAccess;

internal sealed class WorkspaceHistoryWriter(OpenKernDbContext db, IWorkspaceAccess access) : IWorkspaceHistoryWriter
{
    public void RecordRetiredAccess(Guid workspaceId, int version, RetiredFieldInfo previous, RetiredFieldInfo current)
    {
        db.Add(new WorkspaceAuditEntry
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, Version = version, TypeId = current.TypeId,
            FieldId = current.FieldId, Action = "retired_field_policy_changed", ActorIssuer = access.Issuer,
            ActorSubject = access.Subject, RecordedAt = DateTimeOffset.UtcNow,
            PreviousReadRoles = previous.ReadRoles, ReadRoles = current.ReadRoles,
            PreviousReadStates = previous.ReadStates, ReadStates = current.ReadStates,
            PreviousShowRestrictedIds = previous.ShowRestrictedIds, ShowRestrictedIds = current.ShowRestrictedIds
        });
    }

    public void RecordProvisioning(Guid workspaceId, Guid proposalId, int version, ActorIdentity actor, bool activated)
    {
        db.Add(new WorkspaceAuditEntry
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, ProposalId = proposalId, Version = version,
            Action = activated ? "definition_activated" : "startup_proposal_staged", ActorIssuer = actor.Issuer,
            ActorSubject = actor.Subject, RecordedAt = DateTimeOffset.UtcNow
        });
    }

    public void RecordDeliveryOperation(Guid workspaceId, int version, string action, Guid? documentId,
        DeliveryAudit details)
    {
        db.Add(new WorkspaceAuditEntry
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, Version = version, Action = action, DocumentId = documentId,
            Delivery = JsonSerializer.SerializeToElement(details, JsonSerializerOptions.Web),
            ActorIssuer = access.Issuer, ActorSubject = access.Subject, RecordedAt = DateTimeOffset.UtcNow
        });
    }

    public void RecordRoleAssignment(Guid workspaceId, int version, RoleAssignment assignment, bool grant,
        Guid? proposalId = null)
    {
        db.Add(new WorkspaceAuditEntry
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, Version = version, RoleId = assignment.RoleId,
            ProposalId = proposalId,
            Action = grant ? "role_assigned" : "role_revoked", TargetIssuer = assignment.Issuer,
            TargetSubject = assignment.Subject,
            ActorIssuer = access.Issuer, ActorSubject = access.Subject, RecordedAt = DateTimeOffset.UtcNow
        });
    }

    public void RecordRecovery(Guid workspaceId, int version, string roleId)
    {
        db.Add(new WorkspaceAuditEntry
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, Version = version, RoleId = roleId,
            Action = "admin_mapping_recovered",
            ActorIssuer = access.Issuer, ActorSubject = access.Subject, RecordedAt = DateTimeOffset.UtcNow
        });
    }

    public void RecordDocumentGrant(Guid workspaceId, int version, Guid documentId, ActorIdentity grantee, bool grant)
    {
        db.Add(new WorkspaceAuditEntry
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, DocumentId = documentId, Version = version,
            Action = grant ? "document_read_granted" : "document_read_revoked",
            ActorIssuer = access.Issuer, ActorSubject = access.Subject, TargetIssuer = grantee.Issuer,
            TargetSubject = grantee.Subject, RecordedAt = DateTimeOffset.UtcNow
        });
    }

    public void RecordActivation(Guid workspaceId, Guid proposalId, int version)
    {
        RecordDefinitionChange(workspaceId, proposalId, version,
            version == 1 ? "definition_activated" : "definition_migrated");
    }

    public void RecordArchivedErasure(Guid workspaceId, int version, Guid documentId, string typeId, string? number,
        string? fieldId)
    {
        db.Add(new WorkspaceAuditEntry
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, Version = version, DocumentId = documentId,
            DocumentNumber = number, TypeId = typeId, FieldId = fieldId,
            Action = fieldId is null ? "archived_document_deleted" : "archived_field_redacted",
            ActorIssuer = access.Issuer, ActorSubject = access.Subject, RecordedAt = DateTimeOffset.UtcNow
        });
    }

    public void RecordFieldAction(Guid workspaceId, int version, string typeId, string fieldId, string action,
        Guid? proposalId = null, Guid? purgeRequestId = null)
    {
        db.Add(new WorkspaceAuditEntry
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, Version = version, TypeId = typeId, FieldId = fieldId,
            Action = action, ProposalId = proposalId, PurgeRequestId = purgeRequestId,
            ActorIssuer = access.Issuer, ActorSubject = access.Subject, RecordedAt = DateTimeOffset.UtcNow
        });
    }

    public void RecordRoleChange(Guid workspaceId, Guid proposalId, int version, bool assignments)
    {
        RecordDefinitionChange(workspaceId, proposalId, version,
            assignments ? "claim_mappings_changed" : "roles_changed");
    }

    private void RecordDefinitionChange(Guid workspaceId, Guid proposalId, int version, string action)
    {
        db.Add(new WorkspaceAuditEntry
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            ProposalId = proposalId,
            Version = version,
            Action = action,
            ActorIssuer = access.Issuer,
            ActorSubject = access.Subject,
            RecordedAt = DateTimeOffset.UtcNow
        });
    }
}