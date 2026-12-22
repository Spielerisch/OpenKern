using Microsoft.EntityFrameworkCore;
using OpenKern.Components.WorkspacesAndDefinitions.Themes.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkspacesAndDefinitions.Themes.DataAccess;

internal interface IInstallationThemeStore
{
    Task<InstallationTheme> ReadAsync(CancellationToken ct);
    Task<bool> TryPublishAsync(int expectedRevision, string palette, CancellationToken ct);
}

internal sealed class InstallationThemeStore(OpenKernDbContext db) : IInstallationThemeStore
{
    public Task<InstallationTheme> ReadAsync(CancellationToken ct) =>
        db.Read<InstallationTheme>().SingleAsync(t => t.Id == 1, ct);

    public async Task<bool> TryPublishAsync(int expectedRevision, string palette, CancellationToken ct) =>
        await db.Set<InstallationTheme>().Where(t => t.Id == 1 && t.Revision == expectedRevision)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.Palette, palette)
                .SetProperty(t => t.Revision, t => t.Revision + 1), ct) == 1;
}
