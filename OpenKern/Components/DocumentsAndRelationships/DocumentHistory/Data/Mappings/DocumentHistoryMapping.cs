using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Data.Mappings;

internal sealed class DocumentHistoryMapping : IEntityTypeConfiguration<DocumentHistoryEntry>
{
    public void Configure(EntityTypeBuilder<DocumentHistoryEntry> builder)
    {
        builder.ToTable("document_history");
        builder.HasKey(x => new { x.WorkspaceId, x.DocumentId, x.Revision });
        builder.Property(x => x.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(x => x.DocumentId).HasColumnName("document_id");
        builder.Property(x => x.Revision).HasColumnName("revision");
        builder.Property(x => x.Action).HasColumnName("action");
        builder.Property(x => x.TransactionId).HasColumnName("transaction_id");
        builder.Property(x => x.FromState).HasColumnName("from_state");
        builder.Property(x => x.ToState).HasColumnName("to_state");
        builder.Property(x => x.ActorIssuer).HasColumnName("actor_issuer");
        builder.Property(x => x.ActorSubject).HasColumnName("actor_subject");
        builder.Property(x => x.At).HasColumnName("recorded_at");
        builder.Property(x => x.Fields).HasColumnName("fields").HasColumnType("jsonb");
        builder.Property(x => x.Changes).HasColumnName("changes").HasColumnType("jsonb");
        builder.Property(x => x.HasErasedChanges).HasColumnName("has_erased_changes").HasDefaultValue(false);
    }
}