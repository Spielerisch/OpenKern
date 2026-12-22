using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Data.Mappings;

internal sealed class BusinessDocumentMapping : IEntityTypeConfiguration<BusinessDocument>
{
    public void Configure(EntityTypeBuilder<BusinessDocument> builder)
    {
        builder.ToTable("documents");
        builder.HasKey(x => new { x.WorkspaceId, x.DocumentId });
        builder.Property(x => x.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(x => x.DocumentId).HasColumnName("document_id");
        builder.Property(x => x.TypeId).HasColumnName("type_id");
        builder.Property(x => x.Number).HasColumnName("number");
        builder.Property(x => x.State).HasColumnName("state");
        builder.Property(x => x.Archived).HasColumnName("archived").HasDefaultValue(false);
        builder.Property(x => x.Revision).HasColumnName("revision");
        builder.Property(x => x.WriteFence).HasColumnName("write_fence");
        builder.Property(x => x.Fields).HasColumnName("fields").HasColumnType("jsonb");
    }
}