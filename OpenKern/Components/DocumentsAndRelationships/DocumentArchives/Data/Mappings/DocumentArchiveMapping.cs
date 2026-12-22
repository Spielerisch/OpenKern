using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentArchives.Data.Mappings;

internal sealed class DocumentArchiveMapping : IEntityTypeConfiguration<DocumentArchive>
{
    public void Configure(EntityTypeBuilder<DocumentArchive> builder)
    {
        builder.ToTable("document_archives");
        builder.HasKey(a => new { a.WorkspaceId, a.DocumentId, a.Revision });
        builder.Property(a => a.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(a => a.DocumentId).HasColumnName("document_id");
        builder.Property(a => a.Revision).HasColumnName("revision");
        builder.Property(a => a.State).HasColumnName("state");
        builder.Property(a => a.StateLabel).HasColumnName("state_label");
        builder.Property(a => a.Fields).HasColumnName("fields").HasColumnType("jsonb");
        builder.Property(a => a.FieldLabels).HasColumnName("field_labels").HasColumnType("jsonb");
    }
}