using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenKern.BoardWalkthrough;

internal static class SeedInventory
{
    internal static async Task CreateAsync(WalkthroughApi api, Uri inventory)
    {
        var definition =
            JsonNode.Parse(
                await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "examples", "inventory.json")))!;
        DemoRoles.Apply(definition);
        DemoRoles.AddService(definition, "bootstrap", "walkthrough-bootstrap", """
            {
              "warehouse": {"actions":["create","read"]},
              "product": {"actions":["create","read"]},
              "stock": {"actions":["create","read"]},
              "stocktake": {"actions":["create"]}
            }
            """);
        DemoRoles.AddService(definition, "inventoryService", "inventory-service", """
            {
              "warehouse": {"actions":["read"]},
              "product": {"actions":["read"]},
              "stock": {"actions":["read","edit","readHistory"]},
              "stocktake": {"actions":["read","readHistory"]}
            }
            """);
        // Make the stock reference easy to follow from the count to its warehouse and product.
        var stock = definition["documentTypes"]!["stock"]!;
        stock["numberPrefix"] = "STK-";
        definition["documentTypes"]!["stocktake"]!["numberPrefix"] = "ST-";
        // The inventory service needs both labels but can change only the quantity.
        foreach (var field in new[] { "warehouse", "product" })
            stock["fields"]![field]!["editRoles"] = new JsonArray("admin", "editor", "bootstrap");
        using var creator = await api.ServiceClientAsync("bootstrap");
        using var staged = await creator.PostAsJsonAsync("/api/workspaces", definition);
        staged.EnsureSuccessStatusCode();
        var ids = await staged.Content.ReadFromJsonAsync<JsonElement>();
        var workspace = ids.GetProperty("workspaceId").GetGuid();
        var proposal = ids.GetProperty("proposalId").GetGuid();
        var config = api.Services.GetRequiredService<IConfiguration>();
        var destination = $"Destinations:{workspace}:inventory-service:";
        config[destination + "Endpoint"] = new Uri(inventory, $"{workspace}/notify").AbsoluteUri;
        config[destination + "BearerToken"] = api.InventoryToken;
        using var applied =
            await creator.PostAsJsonAsync($"/api/workspaces/{workspace}/proposals/{proposal}/apply", new { });
        applied.EnsureSuccessStatusCode();

        await SeedProductsAsync(creator, workspace);
    }

    private static async Task SeedProductsAsync(HttpClient creator, Guid workspace)
    {
        async Task<Guid> Create(string typeId, object fields)
        {
            using var response =
                await creator.PostAsJsonAsync($"/api/workspaces/{workspace}/documents", new { typeId, fields });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("documentId").GetGuid();
        }

        string[] products =
        [
            "Packing sleeves", "Shipping labels", "Small cartons", "Thermal print rolls", "Return crates",
            "Packing tape", "Shelf labels", "Padded mailers", "Cable ties", "Paper bags", "Pallet wrap",
            "Label holders",
            "Foam inserts", "Packing paper", "Shipping tubes", "Divider trays", "Corner guards", "Document wallets"
        ];
        var productIds = new List<Guid>();
        foreach (var name in products) productIds.Add(await Create("product", new { name }));
        string[] warehouses = ["North warehouse", "West warehouse", "East warehouse"];
        await Create("warehouse", new { name = "Overflow warehouse" });
        for (var w = 0; w < warehouses.Length; w++)
        {
            var warehouse = await Create("warehouse", new { name = warehouses[w] });
            for (var p = 0; p < productIds.Count; p++)
            {
                var quantity = (w, p) switch
                {
                    (0, 0) => 240, (0, 1) => 180, (1, 2) => 96, (0, 2) => 48, (1, 3) => 24, (0, 4) => 12,
                    _ => (w * products.Length + p + 1) / 10m
                };
                var stockId = await Create("stock", new { warehouse, product = productIds[p], quantity });
                if (w == 0 && p == 1)
                    await Create("stocktake", new { stock = stockId, count = 175 });
            }
        }
    }
}
