using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Data.Mappings;

internal sealed class DeletedDocumentMapping : IEntityTypeConfiguration<DeletedDocument>
{
    public void Configure(EntityTypeBuilder<DeletedDocument> builder)
    {
        builder.ToTable("deleted_documents");
        builder.HasKey(d => new { d.WorkspaceId, d.DocumentId });
        builder.Property(d => d.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(d => d.DocumentId).HasColumnName("document_id");
        builder.Property(d => d.TypeId).HasColumnName("type_id");
        builder.Property(d => d.Number).HasColumnName("number");
    }
}