using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Data.Mappings;

internal sealed class TransitionCheckMapping : IEntityTypeConfiguration<TransitionCheck>
{
    public void Configure(EntityTypeBuilder<TransitionCheck> builder)
    {
        builder.ToTable("transition_checks");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).HasColumnName("id");
        builder.Property(c => c.AttemptId).HasColumnName("attempt_id");
        builder.Property(c => c.Destination).HasColumnName("destination");
        builder.Property(c => c.Accepted).HasColumnName("accepted");
        builder.Property(c => c.AcceptedReceiver).HasColumnName("accepted_receiver");
        builder.Property(c => c.AvailableAt).HasColumnName("available_at");
        builder.Property(c => c.LeaseId).HasColumnName("lease_id");
        builder.HasIndex(c => new { c.AttemptId, c.Destination }).IsUnique();
        builder.HasIndex(c => c.AvailableAt).HasFilter("NOT accepted");
    }
}