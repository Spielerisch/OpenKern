using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using OpenKern.Components.QueriesAndExport.Exports.Contracts;
using OpenKern.Components.QueriesAndExport.Views.Contracts;

namespace OpenKern.Components.QueriesAndExport.Exports.Business;

internal sealed class CsvExports(IViewExportRows views) : ICsvExports
{
    public async IAsyncEnumerable<string> LinesAsync(Guid workspaceId, ExportViewRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var (columns, row) in views.StreamAsync(workspaceId, request.ViewId, request.Scope,
                           ct, request.Text, request.SortDirection))
        {
            if (row is null)
            {
                yield return Line(new[] { "documentId", "number", "state", "revision", "archived" }
                    .Concat(columns.Select(c => "fields." + c)));
                continue;
            }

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