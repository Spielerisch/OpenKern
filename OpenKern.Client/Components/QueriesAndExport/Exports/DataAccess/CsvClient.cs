using OpenKern.Client.Components.QueriesAndExport.Views.Contracts;

namespace OpenKern.Client.Components.QueriesAndExport.Exports.DataAccess;

internal sealed class CsvClient(HttpClient api)
{
    public Task<HttpResponseMessage> DownloadAsync(Guid workspace, string view, string? direction, string? text,
        CancellationToken ct)
    {
        var path = $"workspaces/{workspace:D}/views/export.csv?viewId={Uri.EscapeDataString(view)}" +
                   ViewOptions.Encode(direction, text);
        return api.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct);
    }
}
