using System.Data;
using Microsoft.EntityFrameworkCore;

namespace OpenKern.CrossCutting.Persistence;

internal sealed class RepeatableRead(OpenKernDbContext db)
{
    // Keep the data and the permissions used to project it on the same snapshot.
    public async Task<IAsyncDisposable> BeginAsync(CancellationToken ct) =>
        await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
}
