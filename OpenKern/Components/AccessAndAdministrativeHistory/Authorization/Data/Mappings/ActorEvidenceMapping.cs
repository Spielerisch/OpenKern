using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Data.Mappings;

internal sealed class ActorEvidenceMapping : IEntityTypeConfiguration<ActorEvidence>
{
    public void Configure(EntityTypeBuilder<ActorEvidence> builder)
    {
        builder.ToTable("actor_evidence");
        builder.HasKey(x => new { x.Issuer, x.Subject, x.WorkspaceId });
        builder.Property(x => x.Issuer).HasColumnName("issuer");
        builder.Property(x => x.Subject).HasColumnName("subject");
        builder.Property(x => x.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(x => x.WatchedClaims).HasColumnName("watched_claims").HasColumnType("jsonb");
        builder.Property(x => x.MatchedClaims).HasColumnName("matched_claims").HasColumnType("jsonb");
        builder.Property(x => x.IssuedAt).HasColumnName("issued_at");
    }
}
