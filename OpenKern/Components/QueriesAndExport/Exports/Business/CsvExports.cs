using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using OpenKern.Components.QueriesAndExport.Exports.Contracts;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.QueriesAndExport.Exports.Business;

internal sealed class CsvExports(IViewExportRows views) : ICsvExports
{
    public async IAsyncEnumerable<string> LinesAsync(Guid workspaceId, ExportViewRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var sent = new HashSet<Guid>();
        Task<ViewQueryResult> ReadAsync(bool headerOnly) =>
            views.ReadAsync(workspaceId, request.ViewId, request.Scope, sent, headerOnly, ct,
                request.Text, request.SortDirection);
        var header = await ReadAsync(true);
        var columns = header.ExportColumns;
        yield return Line(
            new[] { "documentId", "number", "state", "revision", "archived" }
                .Concat(columns.Select(c => "fields." + c)));
        while (true)
        {
            ViewPage next;
            try
            {
                next = (await ReadAsync(false)).Page;
            }
            catch (WorkspaceProblemException ex) when (ex.Code is "forbidden" or "view_not_found")
            {
                // The header is already on the wire. The stream ends at the last authorized row.
                yield break;
            }

            if (next.Items.Count == 0) yield break;
            var row = next.Items[0];
            sent.Add(row.DocumentId);
            var metadata = new[]
            {
                row.DocumentId.ToString("D"), row.Number, row.State,
                row.Revision.ToString(CultureInfo.InvariantCulture), row.Archived ? "true" : "false"
            };
            yield return Line(metadata.Concat(columns.Select(column => !row.Fields.TryGetProperty(column, out var value)
                ? null
                : value.ValueKind == JsonValueKind.String
                    ? value.GetString()
                    : value.GetRawText())));
        }
    }

    private static string Line(IEnumerable<string?> cells)
    {
        return string.Join(",", cells.Select(value => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"")) + "\r\n";
    }
}