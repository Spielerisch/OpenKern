using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

namespace OpenKern.BoardWalkthrough;

// This external service owns the interpretation of a count. Only the kernel writes Stock.
internal sealed class InventoryReceiver(Func<CancellationToken, Task<HttpClient>> openAsync) : IDisposable
{
    private sealed record Balance(Guid WorkspaceId, Guid WarehouseId, string Warehouse, Guid ProductId,
        string Product, decimal Quantity, [property: JsonInclude] Guid StockId,
        long StockRevision, [property: JsonInclude] Guid StocktakeId,
        [property: JsonInclude] long ApprovedRevision, DateTimeOffset ApprovedAt);

    private sealed record Adjustment(Guid RequestId, DocumentView Stock);

    // Keep retry protection with the stock ID, even if a different stock record later occupies its old location.
    private readonly Dictionary<(Guid Workspace, Guid Stock), Balance> latest = [];
    private readonly Dictionary<(Guid Workspace, RevisionNotice Notice), Adjustment> pending = [];
    private readonly SemaphoreSlim gate = new(1);

    internal IResult Inspect()
    {
        lock (latest)
            return Results.Ok(latest.Values.OrderByDescending(b => b.ApprovedAt)
                .DistinctBy(b => (b.WorkspaceId, b.WarehouseId, b.ProductId))
                .OrderBy(b => b.Warehouse, StringComparer.CurrentCulture)
                .ThenBy(b => b.Product, StringComparer.CurrentCulture).ToArray());
    }

    internal async Task<IResult> NotifyAsync(Guid workspace, RevisionNotice notice, CancellationToken ct)
    {
        using var receiver = await openAsync(ct);
        var root = $"/api/workspaces/{workspace}/documents";
        var approved = await receiver.GetFromJsonAsync<DocumentRevision>(
            $"{root}/{notice.DocumentId}/revisions/{notice.Revision}", ct);
        if (approved is not { TypeId: "stocktake", TransactionId: "approve", ToState: "approved" })
            return Results.BadRequest();

        var stockId = approved.Fields.GetProperty("stock").GetGuid();
        var count = approved.Fields.GetProperty("count").GetDecimal();
        var path = $"{root}/{stockId}";
        var key = (workspace, stockId);
        var delivery = (workspace, notice);
        await gate.WaitAsync(ct);
        try
        {
            // Separate stocktakes can be delivered out of order. Never undo a newer count.
            Balance? previous;
            lock (latest) latest.TryGetValue(key, out previous);
            if (previous is not null && previous.ApprovedAt >= approved.At)
            {
                pending.Remove(delivery);
                if (previous.ApprovedAt == approved.At &&
                    (previous.StocktakeId != notice.DocumentId || previous.ApprovedRevision != notice.Revision))
                    return Results.Conflict();
                return Results.NoContent();
            }

            if (!pending.TryGetValue(delivery, out var adjustment))
            {
                var current = await receiver.GetFromJsonAsync<DocumentView>(path, ct);
                if (current is not { TypeId: "stock", Archived: false }) return Results.Conflict();

                // The approval links to a stock ID whose warehouse and product can change.
                // Refuse subsequent edits and moves, including those before the first delivery.
                // Our own earlier reconciliation can safely be superseded by this newer count.
                if (current.Revision != previous?.StockRevision)
                {
                    var snapshot = await receiver.GetFromJsonAsync<DocumentRevision>(
                        $"{path}/revisions/{current.Revision}", ct);
                    if (snapshot is null || snapshot.At >= approved.At) return Results.Conflict();
                }

                adjustment = new Adjustment(Guid.NewGuid(), current);
                pending[delivery] = adjustment;
            }

            // If the response is lost, redelivery must replay the same key, revision and body.
            var stock = adjustment.Stock;
            var warehouse = stock.Fields.GetProperty("warehouse").GetGuid();
            var product = stock.Fields.GetProperty("product").GetGuid();
            var warehouseName = stock.ReferenceLabels![warehouse];
            var productName = stock.ReferenceLabels[product];
            using var patch = new HttpRequestMessage(HttpMethod.Patch, path);
            patch.Headers.Add("Idempotency-Key", adjustment.RequestId.ToString());
            patch.Content = JsonContent.Create(new { expectedRevision = stock.Revision, fields = new { quantity = count } });
            using var response = await receiver.SendAsync(patch, ct);
            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                // Never rebase a stale count onto a concurrent edit. Recheck on redelivery.
                pending.Remove(delivery);
                return Results.Conflict();
            }

            response.EnsureSuccessStatusCode();
            var result = (await response.Content.ReadFromJsonAsync<DocumentWriteResult>(ct))!;
            var balance = new Balance(workspace, warehouse, warehouseName, product, productName,
                count, stockId, result.Revision, approved.DocumentId, approved.Revision, approved.At);
            lock (latest) latest[key] = balance;
            pending.Remove(delivery);
            Console.Error.WriteLine($"[Inventory service] {balance.Warehouse} · {balance.Product} · " +
                                    $"on hand {balance.Quantity}, stock revision {balance.StockRevision}");
            return Results.NoContent();
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();
}
