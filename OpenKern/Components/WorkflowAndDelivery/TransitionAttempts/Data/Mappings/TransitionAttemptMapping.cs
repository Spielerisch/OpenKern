using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Data.Mappings;

internal sealed class TransitionAttemptMapping : IEntityTypeConfiguration<TransitionAttempt>
{
    public void Configure(EntityTypeBuilder<TransitionAttempt> builder)
    {
        builder.ToTable("transition_attempts");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).HasColumnName("id");
        builder.Property(a => a.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(a => a.DocumentId).HasColumnName("document_id");
        builder.Property(a => a.TypeId).HasColumnName("type_id");
        builder.Property(a => a.BaseRevision).HasColumnName("base_revision");
        builder.Property(a => a.TransactionId).HasColumnName("transaction_id");
        builder.Property(a => a.SourceState).HasColumnName("source_state");
        builder.Property(a => a.TargetState).HasColumnName("target_state");
        builder.Property(a => a.Issuer).HasColumnName("issuer");
        builder.Property(a => a.Subject).HasColumnName("subject");
        builder.Property(a => a.Edits).HasColumnName("edits").HasColumnType("jsonb");
        builder.Property(a => a.ProposedFields).HasColumnName("proposed_fields").HasColumnType("jsonb");
        builder.Property(a => a.ProposedFieldIds).HasColumnName("proposed_field_ids");
        builder.Property(a => a.CreatedAt).HasColumnName("created_at");
        builder.Property(a => a.Deadline).HasColumnName("deadline");
        builder.Property(a => a.Status).HasColumnName("status");
        builder.Property(a => a.Reason).HasColumnName("reason");
        builder.Property(a => a.FinishedAt).HasColumnName("finished_at");
        builder.Property(a => a.CancelledByIssuer).HasColumnName("cancelled_by_issuer");
        builder.Property(a => a.CancelledBySubject).HasColumnName("cancelled_by_subject");
        builder.HasIndex(a => new { a.WorkspaceId, a.DocumentId }).IsUnique().HasFilter("status = 'pending'");
        builder.HasIndex(a => a.Deadline).HasFilter("status = 'pending' AND deadline IS NOT NULL");
    }
}