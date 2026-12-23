using Microsoft.EntityFrameworkCore;
using Npgsql;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.QueriesAndExport.Views.DataAccess;

internal interface IExportCursor
{
    Task OpenAsync(CancellationToken ct);
    Task DeclareAsync(IOrderedQueryable<BusinessDocument> rows, CancellationToken ct);
    Task<Guid[]> NextAsync(CancellationToken ct);
    Task<string> SnapshotAsync(CancellationToken ct);
    Task CloseAsync();
}

// A held cursor sorts the authorized keys once, including arbitrary JSON sort fields.
// Only IDs survive commit. Subsequent reads use the documents (workspace_id, document_id)
// primary key and fresh snapshots without holding a transaction open across network writes.
internal sealed class ExportCursor(OpenKernDbContext db) : IExportCursor
{
    private bool declared;

    public Task OpenAsync(CancellationToken ct) => db.Database.OpenConnectionAsync(ct);

    public async Task DeclareAsync(IOrderedQueryable<BusinessDocument> rows, CancellationToken ct)
    {
        await using var command = rows.Select(d => d.DocumentId).CreateDbCommand();
        command.CommandText = "DECLARE export_ids NO SCROLL CURSOR WITH HOLD FOR " + command.CommandText;
        await command.ExecuteNonQueryAsync(ct);
        declared = true;
    }

    public Task<Guid[]> NextAsync(CancellationToken ct) =>
        db.Database.SqlQueryRaw<Guid>("FETCH FORWARD 100 FROM export_ids").ToArrayAsync(ct);

    // PostgreSQL's snapshot includes xmin, xmax and all in-progress top-level transaction IDs.
    // Even an older transaction committing after the batch read invalidates the batch.
    public async Task<string> SnapshotAsync(CancellationToken ct)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT pg_current_snapshot()::text";
        return (string)(await command.ExecuteScalarAsync(ct))!;
    }

    public async Task CloseAsync()
    {
        try
        {
            if (declared) await db.Database.ExecuteSqlRawAsync("CLOSE export_ids");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InvalidCursorName)
        {
            // A rollback during header creation already removed the cursor.
        }
        finally
        {
            declared = false;
            await db.Database.CloseConnectionAsync();
        }
    }
}
