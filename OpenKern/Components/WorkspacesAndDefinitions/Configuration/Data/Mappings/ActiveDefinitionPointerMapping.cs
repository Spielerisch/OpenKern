using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Data.Mappings;

internal sealed class ActiveDefinitionPointerMapping : IEntityTypeConfiguration<ActiveDefinitionPointer>
{
    public void Configure(EntityTypeBuilder<ActiveDefinitionPointer> builder)
    {
        builder.ToTable("active_definitions");
        builder.HasKey(x => x.WorkspaceId);
        builder.Property(x => x.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(x => x.Version).HasColumnName("version");
    }
}