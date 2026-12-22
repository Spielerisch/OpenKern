using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Data.Mappings;

internal sealed class RetiredFieldMapping : IEntityTypeConfiguration<RetiredField>
{
    public void Configure(EntityTypeBuilder<RetiredField> builder)
    {
        builder.ToTable("retired_fields");
        builder.HasKey(f => new { f.WorkspaceId, f.TypeId, f.FieldId });
        builder.Property(f => f.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(f => f.TypeId).HasColumnName("type_id");
        builder.Property(f => f.FieldId).HasColumnName("field_id");
        builder.Property(f => f.Label).HasColumnName("label");
        builder.Property(f => f.ReadRoles).HasColumnName("read_roles").HasColumnType("text[]");
        builder.Property(f => f.ReadStates).HasColumnName("read_states").HasColumnType("text[]");
        builder.Property(f => f.ShowRestrictedIds).HasColumnName("show_restricted_ids").HasDefaultValue(false);
        builder.Property(f => f.TargetType).HasColumnName("target_type");
        builder.Property(f => f.OnTargetDelete).HasColumnName("on_target_delete");
        builder.Property(f => f.RetiredVersion).HasColumnName("retired_version");
        builder.Property(f => f.PurgedAt).HasColumnName("purged_at");
    }
}