using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Data.Mappings;

internal sealed class DefinitionProposalMapping : IEntityTypeConfiguration<DefinitionProposal>
{
    public void Configure(EntityTypeBuilder<DefinitionProposal> builder)
    {
        builder.ToTable("definition_proposals");
        builder.HasKey(x => new { x.WorkspaceId, x.Id });
        builder.Property(x => x.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.BaseVersion).HasColumnName("base_version");
        builder.Property(x => x.AppliedVersion).HasColumnName("applied_version");
        builder.Property(x => x.Definition).HasColumnName("definition").HasColumnType("jsonb");
        builder.Property(x => x.Backfills).HasColumnName("backfills").HasColumnType("jsonb");
        builder.Property(x => x.Mappings).HasColumnName("mappings").HasColumnType("jsonb");
    }
}