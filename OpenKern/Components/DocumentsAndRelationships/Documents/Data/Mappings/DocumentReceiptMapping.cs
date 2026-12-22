using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Data.Mappings;

internal sealed class DocumentReceiptMapping : IEntityTypeConfiguration<DocumentReceipt>
{
    public void Configure(EntityTypeBuilder<DocumentReceipt> builder)
    {
        builder.ToTable("document_receipts");
        builder.HasKey(x => new { x.WorkspaceId, x.Issuer, x.Subject, x.Key }).HasName("pk_document_receipts");
        builder.Property(x => x.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(x => x.Issuer).HasColumnName("issuer");
        builder.Property(x => x.Subject).HasColumnName("subject");
        builder.Property(x => x.Key).HasColumnName("request_id");
        builder.Property(x => x.Digest).HasColumnName("digest");
        builder.Property(x => x.ArchivedStateDigest).HasColumnName("archived_state_digest");
        builder.Property(x => x.Status).HasColumnName("status");
        builder.Property(x => x.DocumentId).HasColumnName("document_id");
        builder.Property(x => x.Revision).HasColumnName("revision");
        builder.Property(x => x.AttemptId).HasColumnName("attempt_id");
    }
}