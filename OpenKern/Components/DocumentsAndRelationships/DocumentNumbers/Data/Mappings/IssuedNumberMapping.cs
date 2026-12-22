using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentNumbers.Data.Mappings;

internal sealed class IssuedNumberMapping : IEntityTypeConfiguration<IssuedNumber>
{
    public void Configure(EntityTypeBuilder<IssuedNumber> builder)
    {
        builder.ToTable("document_numbers");
        builder.HasKey(x => new { x.WorkspaceId, x.Number }).HasName("pk_document_numbers");
        builder.HasIndex(x => new { x.WorkspaceId, x.TypeId, x.Sequence }).IsUnique()
            .HasDatabaseName("ix_document_number_sequence");
        builder.Property(x => x.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(x => x.TypeId).HasColumnName("type_id");
        builder.Property(x => x.Prefix).HasColumnName("prefix");
        builder.Property(x => x.Sequence).HasColumnName("sequence");
        builder.Property(x => x.Number).HasColumnName("number");
    }
}