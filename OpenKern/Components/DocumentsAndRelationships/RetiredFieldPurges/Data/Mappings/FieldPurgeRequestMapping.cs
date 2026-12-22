using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.Data.Mappings;

internal sealed class FieldPurgeRequestMapping : IEntityTypeConfiguration<FieldPurgeRequest>
{
    public void Configure(EntityTypeBuilder<FieldPurgeRequest> builder)
    {
        builder.ToTable("field_purge_requests");
        builder.HasKey(p => new { p.WorkspaceId, p.Id });
        builder.HasIndex(p => new { p.WorkspaceId, p.TypeId, p.FieldId }).IsUnique();
        builder.Property(p => p.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(p => p.Id).HasColumnName("id");
        builder.Property(p => p.TypeId).HasColumnName("type_id");
        builder.Property(p => p.FieldId).HasColumnName("field_id");
        builder.Property(p => p.RequestedByIssuer).HasColumnName("requested_by_issuer");
        builder.Property(p => p.RequestedBySubject).HasColumnName("requested_by_subject");
        builder.Property(p => p.RequestedAt).HasColumnName("requested_at");
        builder.Property(p => p.ExecutedByIssuer).HasColumnName("executed_by_issuer");
        builder.Property(p => p.ExecutedBySubject).HasColumnName("executed_by_subject");
        builder.Property(p => p.ExecutedAt).HasColumnName("executed_at");
    }
}