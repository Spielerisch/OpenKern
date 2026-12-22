using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.Data.Mappings;

internal sealed class DocumentReadGrantMapping : IEntityTypeConfiguration<DocumentReadGrant>
{
    public void Configure(EntityTypeBuilder<DocumentReadGrant> grant)
    {
        grant.ToTable("document_read_grants");
        grant.HasKey(g => new { g.WorkspaceId, g.Issuer, g.Subject, g.DocumentId });
        grant.Property(g => g.WorkspaceId).HasColumnName("workspace_id");
        grant.Property(g => g.DocumentId).HasColumnName("document_id");
        grant.Property(g => g.Issuer).HasColumnName("issuer");
        grant.Property(g => g.Subject).HasColumnName("subject");
    }
}