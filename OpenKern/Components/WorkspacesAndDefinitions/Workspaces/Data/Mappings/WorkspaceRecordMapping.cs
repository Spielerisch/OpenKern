using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Data.Mappings;

internal sealed class WorkspaceRecordMapping : IEntityTypeConfiguration<WorkspaceRecord>
{
    public void Configure(EntityTypeBuilder<WorkspaceRecord> builder)
    {
        builder.ToTable("workspaces");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CreatorIssuer).HasColumnName("creator_issuer");
        builder.Property(x => x.CreatorSubject).HasColumnName("creator_subject");
        builder.Property(x => x.DeliveryKey).HasColumnName("delivery_key")
            .HasDefaultValueSql("uuid_send(gen_random_uuid()) || uuid_send(gen_random_uuid())");
    }
}