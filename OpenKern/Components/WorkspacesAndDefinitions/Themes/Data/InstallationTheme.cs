using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenKern.Components.WorkspacesAndDefinitions.Themes.Data;

internal sealed class InstallationTheme
{
    public int Id { get; set; }
    public int Revision { get; set; }
    public string Palette { get; set; } = "{}";
}

internal sealed class InstallationThemeMapping : IEntityTypeConfiguration<InstallationTheme>
{
    public void Configure(EntityTypeBuilder<InstallationTheme> builder)
    {
        builder.ToTable("installation_theme");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever().HasColumnName("id");
        builder.Property(t => t.Revision).HasColumnName("revision");
        builder.Property(t => t.Palette).HasColumnName("palette").HasColumnType("jsonb");
        builder.HasData(new InstallationTheme { Id = 1 });
    }
}
