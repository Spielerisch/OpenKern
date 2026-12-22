using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Data.Mappings;

internal sealed class UniqueValueMapping : IEntityTypeConfiguration<UniqueValue>
{
    public void Configure(EntityTypeBuilder<UniqueValue> builder)
    {
        builder.ToTable("document_unique_values");
        builder.HasKey(x => new { x.WorkspaceId, x.TypeId, x.Rule, x.Value }).HasName("pk_document_unique_values");
        builder.HasIndex(x => new { x.WorkspaceId, x.DocumentId, x.Rule }).IsUnique();
        builder.Property(x => x.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(x => x.DocumentId).HasColumnName("document_id");
        builder.Property(x => x.TypeId).HasColumnName("type_id");
        builder.Property(x => x.Rule).HasColumnName("rule");
        builder.Property(x => x.Value).HasColumnName("value");
    }
}