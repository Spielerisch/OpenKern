using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.WorkspacesAndDefinitions.StartupProvisioning.Data;

internal sealed class StartupInput
{
    public Guid WorkspaceId { get; init; }
    public JsonElement? LastInput { get; set; }
    public Guid? ProposalId { get; set; }
}

internal sealed class StartupInputMapping : IEntityTypeConfiguration<StartupInput>
{
    public void Configure(EntityTypeBuilder<StartupInput> builder)
    {
        builder.ToTable("startup_inputs");
        builder.HasKey(i => i.WorkspaceId);
        builder.Property(i => i.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(i => i.LastInput).HasColumnName("last_input").HasColumnType("jsonb");
        builder.Property(i => i.ProposalId).HasColumnName("proposal_id");
    }
}