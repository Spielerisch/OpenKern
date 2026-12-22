using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Data.Mappings;

internal sealed class RevisionNotificationMapping : IEntityTypeConfiguration<RevisionNotification>
{
    public void Configure(EntityTypeBuilder<RevisionNotification> builder)
    {
        builder.ToTable("revision_notifications");
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Id).HasColumnName("id");
        builder.Property(n => n.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(n => n.DocumentId).HasColumnName("document_id");
        builder.Property(n => n.Revision).HasColumnName("revision");
        builder.Property(n => n.Destination).HasColumnName("destination");
        builder.Property(n => n.AvailableAt).HasColumnName("available_at");
        builder.Property(n => n.LeaseId).HasColumnName("lease_id");
        builder.Property(n => n.AcknowledgedAt).HasColumnName("acknowledged_at");
        builder.Property(n => n.LastFailedAt).HasColumnName("last_failed_at");
        builder.Property(n => n.SkippedAt).HasColumnName("skipped_at");
        builder.HasIndex(n => new { n.WorkspaceId, n.DocumentId, n.Destination, n.Revision }).IsUnique();
        builder.HasIndex(n => n.AvailableAt).HasFilter("acknowledged_at IS NULL AND skipped_at IS NULL");
    }
}