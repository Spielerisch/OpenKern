using Microsoft.EntityFrameworkCore;

namespace OpenKern.CrossCutting.Persistence;

public sealed class OpenKernDbContext(DbContextOptions<OpenKernDbContext> options) : DbContext(options)
{
    internal IQueryable<T> Read<T>() where T : class
    {
        return Set<T>().AsNoTracking();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OpenKernDbContext).Assembly);
    }
}