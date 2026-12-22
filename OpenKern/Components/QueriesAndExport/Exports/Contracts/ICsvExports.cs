namespace OpenKern.Components.QueriesAndExport.Exports.Contracts;

public interface ICsvExports
{
    IAsyncEnumerable<string> LinesAsync(Guid workspaceId, ExportViewRequest request, CancellationToken ct);
}