using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Data.Mappings;

internal sealed class WorkspaceAuditEntryMapping : IEntityTypeConfiguration<WorkspaceAuditEntry>
{
    public void Configure(EntityTypeBuilder<WorkspaceAuditEntry> builder)
    {
        builder.ToTable("workspace_history");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(x => x.ProposalId).HasColumnName("proposal_id");
        builder.Property(x => x.DocumentId).HasColumnName("document_id");
        builder.Property(x => x.Delivery).HasColumnName("delivery").HasColumnType("jsonb");
        builder.Property(x => x.DocumentNumber).HasColumnName("document_number");
        builder.Property(x => x.TypeId).HasColumnName("type_id");
        builder.Property(x => x.FieldId).HasColumnName("field_id");
        builder.Property(x => x.RoleId).HasColumnName("role_id");
        builder.Property(x => x.PurgeRequestId).HasColumnName("purge_request_id");
        builder.Property(x => x.PreviousReadRoles).HasColumnName("previous_read_roles");
        builder.Property(x => x.ReadRoles).HasColumnName("read_roles");
        builder.Property(x => x.PreviousReadStates).HasColumnName("previous_read_states");
        builder.Property(x => x.ReadStates).HasColumnName("read_states");
        builder.Property(x => x.PreviousShowRestrictedIds).HasColumnName("previous_show_restricted_ids");
        builder.Property(x => x.ShowRestrictedIds).HasColumnName("show_restricted_ids");
        builder.Property(x => x.TargetIssuer).HasColumnName("target_issuer");
        builder.Property(x => x.TargetSubject).HasColumnName("target_subject");
        builder.Property(x => x.Version).HasColumnName("version");
        builder.Property(x => x.Action).HasColumnName("action");
        builder.Property(x => x.ActorIssuer).HasColumnName("actor_issuer");
        builder.Property(x => x.ActorSubject).HasColumnName("actor_subject");
        builder.Property(x => x.RecordedAt).HasColumnName("recorded_at");
    }
}