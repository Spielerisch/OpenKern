using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.WorkflowAndDelivery.Destinations.Data.Mappings;

internal sealed class WorkspaceDestinationBindingMapping : IEntityTypeConfiguration<WorkspaceDestinationBinding>
{
    public void Configure(EntityTypeBuilder<WorkspaceDestinationBinding> builder)
    {
        builder.ToTable("workspace_destination_bindings");
        builder.HasKey(b => new { b.WorkspaceId, b.Name });
        builder.Property(b => b.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(b => b.Name).HasColumnName("name");
        builder.Property(b => b.ProtectedConnection).HasColumnName("protected_connection");
        builder.Property(b => b.Revision).HasColumnName("revision");
        builder.Property(b => b.TargetProfile).HasColumnName("target_profile");
    }
}