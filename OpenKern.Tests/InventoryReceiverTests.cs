using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using OpenKern.BoardWalkthrough;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    // Manually deliver notices to the real walkthrough receiver to control ordering and transport failures.
    [Fact]
    public async Task InventoryReceiverReplaysALostResponseAndIgnoresDuplicatesAndOlderCounts()
    {
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, ReceiverDefinition());
        using var editor = host.As("editor", "inventory-counters");
        var product = await CreateDocument(editor, workspace, "product", new { name = "Labels" });
        async Task<Guid> Stock(string name)
        {
            var warehouse = await CreateDocument(editor, workspace, "warehouse", new { name });
            return await CreateDocument(editor, workspace, "stock", new { warehouse, product, quantity = 180 });
        }

        var stock = await Stock("North");
        var other = await Stock("West");
        var path = DocumentUrl(workspace, stock);
        async Task<RevisionNotice> Approve(int count)
        {
            var id = await CreateDocument(editor, workspace, "stocktake", new { stock, count });
            var url = DocumentUrl(workspace, id);
            await Transition(editor, url, "submit", 1);
            await Transition(editor, url, "approve", 2);
            return new RevisionNotice(id, 3);
        }

        var old = await Approve(170);
        var current = await Approve(175);
        var next = await Approve(176);
        await Write(editor, HttpMethod.Patch, DocumentUrl(workspace, current.DocumentId),
            new { expectedRevision = 3, fields = new { count = 999 } }, HttpStatusCode.OK);
        var loseResponse = true;
        using var receiver = new InventoryReceiver(_ => Task.FromResult(ReceiverClient(host, new InterceptPatch(
            after: () =>
            {
                if (!loseResponse) return;
                loseResponse = false;
                throw new HttpRequestException("Response lost after successful PATCH.");
            }))));

        Task<IResult> Deliver(RevisionNotice notice) => receiver.NotifyAsync(workspace, notice, default);
        await Assert.ThrowsAsync<HttpRequestException>(() => Deliver(current));
        foreach (var delivery in await Task.WhenAll(Deliver(current), Deliver(current)))
            Assert.Equal(204, Assert.IsAssignableFrom<IStatusCodeHttpResult>(delivery).StatusCode);
        Assert.Equal(204, Assert.IsAssignableFrom<IStatusCodeHttpResult>(await Deliver(old)).StatusCode);
        Assert.Equal(204, Assert.IsAssignableFrom<IStatusCodeHttpResult>(await Deliver(next)).StatusCode);

        var balances = Assert.IsAssignableFrom<IValueHttpResult>(receiver.Inspect()).Value;
        var balance = Assert.Single(JsonSerializer.SerializeToElement(balances, JsonSerializerOptions.Web).EnumerateArray());
        Assert.Equal(stock, balance.GetProperty("stockId").GetGuid());
        Assert.Equal(product, balance.GetProperty("productId").GetGuid());
        Assert.Equal("North", String(balance, "warehouse"));
        Assert.Equal(176m, balance.GetProperty("quantity").GetDecimal());
        Assert.Equal(next.DocumentId, balance.GetProperty("stocktakeId").GetGuid());

        var history = (await editor.GetFromJsonAsync<DocumentRevision[]>(path + "/history"))!;
        Assert.Equal([180m, 175m, 176m], history.Select(r => r.Fields.GetProperty("quantity").GetDecimal()));
        Assert.All(history.Skip(1), revision => Assert.Equal("inventory-service", revision.ActorSubject));
        var west = await editor.GetFromJsonAsync<DocumentView>(DocumentUrl(workspace, other));
        Assert.Equal(1, west!.Revision);
        Assert.Equal(180m, west.Fields.GetProperty("quantity").GetDecimal());
    }

    [Theory]
    [InlineData("warehouse", false)]
    [InlineData("product", false)]
    [InlineData("quantity", false)]
    [InlineData("warehouse", true)]
    [InlineData("product", true)]
    [InlineData("quantity", true)]
    public async Task InventoryReceiverCannotOverwriteStockChangedSinceApproval(string field, bool race)
    {
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, ReceiverDefinition());
        using var editor = host.As("editor", "inventory-counters");
        var warehouse = await CreateDocument(editor, workspace, "warehouse", new { name = "North" });
        var product = await CreateDocument(editor, workspace, "product", new { name = "Labels" });
        var stock = await CreateDocument(editor, workspace, "stock", new { warehouse, product, quantity = 180 });
        var path = DocumentUrl(workspace, stock);
        var take = await CreateDocument(editor, workspace, "stocktake", new { stock, count = 175 });
        var url = DocumentUrl(workspace, take);
        await Transition(editor, url, "submit", 1);
        await Transition(editor, url, "approve", 2);

        async Task ChangeStock()
        {
            object replacement = field == "quantity" ? 185 : await CreateDocument(editor, workspace, field,
                new { name = "Replacement" });
            await Write(editor, HttpMethod.Patch, path, new
            {
                expectedRevision = 1, fields = new Dictionary<string, object> { [field] = replacement }
            }, HttpStatusCode.OK);
        }

        if (!race) await ChangeStock();
        var inject = race;
        using var receiver = new InventoryReceiver(_ => Task.FromResult(ReceiverClient(host, new InterceptPatch(
            before: async () =>
            {
                if (!inject) return;
                inject = false;
                await ChangeStock();
            }))));
        var first = await receiver.NotifyAsync(workspace, new RevisionNotice(take, 3), default);
        var retry = await receiver.NotifyAsync(workspace, new RevisionNotice(take, 3), default);
        Assert.Equal(409, Assert.IsAssignableFrom<IStatusCodeHttpResult>(retry).StatusCode);
        Assert.Equal(409, Assert.IsAssignableFrom<IStatusCodeHttpResult>(first).StatusCode);

        var current = await editor.GetFromJsonAsync<DocumentView>(path);
        Assert.Equal(2, current!.Revision);
        Assert.Equal(field == "quantity" ? 185m : 180m, current.Fields.GetProperty("quantity").GetDecimal());
    }

    private static JsonNode ReceiverDefinition()
    {
        var definition = Example("inventory");
        var counter = definition["roles"]!["counter"]!["documents"]!["stock"]!;
        counter["actions"] = new JsonArray("create", "read", "edit", "readHistory");
        var receiver = definition["roles"]!["receiver"]!["documents"]!;
        receiver["stock"]!["actions"]!.AsArray().Add("readHistory");
        receiver["warehouse"] = JsonNode.Parse("""{"actions":["read"]}""");
        receiver["product"] = JsonNode.Parse("""{"actions":["read"]}""");
        return definition;
    }

    private static HttpClient ReceiverClient(WorkspaceApiHost host, DelegatingHandler handler)
    {
        using var identity = host.As("inventory-service", "inventory-services");
        var client = host.CreateDefaultClient(handler);
        client.DefaultRequestHeaders.Authorization = identity.DefaultRequestHeaders.Authorization;
        return client;
    }

    private sealed class InterceptPatch(Func<Task>? before = null, Action? after = null) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method != HttpMethod.Patch) return await base.SendAsync(request, ct);
            if (before is not null) await before();
            var response = await base.SendAsync(request, ct);
            try
            {
                if (response.IsSuccessStatusCode) after?.Invoke();
                return response;
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
    }
}
