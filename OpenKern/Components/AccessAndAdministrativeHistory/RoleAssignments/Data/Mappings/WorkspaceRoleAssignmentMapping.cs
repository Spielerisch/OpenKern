using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Data.Mappings;

internal sealed class WorkspaceRoleAssignmentMapping : IEntityTypeConfiguration<WorkspaceRoleAssignment>
{
    public void Configure(EntityTypeBuilder<WorkspaceRoleAssignment> builder)
    {
        builder.ToTable("workspace_role_assignments");
        builder.HasKey(a => new { a.WorkspaceId, a.Issuer, a.Subject, a.RoleId });
        builder.HasIndex(a => new { a.WorkspaceId, a.RoleId });
        builder.Property(a => a.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(a => a.Issuer).HasColumnName("issuer");
        builder.Property(a => a.Subject).HasColumnName("subject");
        builder.Property(a => a.RoleId).HasColumnName("role_id");
    }
}