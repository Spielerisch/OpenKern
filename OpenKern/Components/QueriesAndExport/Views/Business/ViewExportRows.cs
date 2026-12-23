using System.Runtime.CompilerServices;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Components.QueriesAndExport.Views.DataAccess;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.QueriesAndExport.Views.Business;

internal sealed class ViewExportRows(SharedViewQuery query, IExportCursor cursor, RepeatableRead read) : IViewExportRows
{
    public async IAsyncEnumerable<ViewExportLine> StreamAsync(Guid workspaceId, string viewId, string scope,
        [EnumeratorCancellation] CancellationToken ct, string? text, string? sortDirection)
    {
        if (sortDirection is not (null or "asc" or "desc"))
            throw new WorkspaceProblemException(400, "invalid_sort", "Choose asc or desc for the published sort field.");
        if (scope is not ("active" or "archived" or "both"))
            throw new WorkspaceProblemException(400, "invalid_scope", "Choose active, archived or both.");

        Task<ViewQueryResult> ReadAsync(Guid[] ids) =>
            query.RunAsync(workspaceId, viewId, scope, 0, ids.Length, ct, ids, sortDirection: sortDirection, text: text);

        await cursor.OpenAsync(ct);
        try
        {
            var header = await read.RunAsync(() => ReadAsync([]), ct);
            yield return new ViewExportLine(header.ExportColumns, null);

            while (await cursor.NextAsync(ct) is { Length: > 0 } ids)
            {
                string? snapshot = null;
                Dictionary<Guid, DocumentView> rows = [];
                for (var index = 0; index < ids.Length; index++)
                {
                    // A client may pause between any two rows. Never emit a prefetched
                    // value after the database has changed without reauthorizing it.
                    if (snapshot is null || snapshot != await cursor.SnapshotAsync(ct))
                    {
                        try
                        {
                            (snapshot, rows) = await read.RunAsync(async () =>
                            {
                                var current = await cursor.SnapshotAsync(ct);
                                var result = await ReadAsync(ids[index..]);
                                return (current, result.Page.Items.ToDictionary(row => row.DocumentId));
                            }, ct);
                        }
                        catch (WorkspaceProblemException ex) when (ex.Code is "forbidden" or "view_not_found")
                        {
                            yield break;
                        }
                    }

                    if (rows.TryGetValue(ids[index], out var row))
                        yield return new ViewExportLine(header.ExportColumns, row);
                }
            }
        }
        finally
        {
            await cursor.CloseAsync();
        }
    }
}
