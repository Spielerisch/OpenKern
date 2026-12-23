using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    private static readonly object ReviewStateMapping =
        new { typeId = "issue", from = "inReview", to = "awaitingApproval" };

    [Fact]
    public async Task ActiveMigrationRenamesTheIssueReviewStateAndPreservesInventoryOnTheSameBuild()
    {
        var candidate = RenameReview(Example("issue-tracker"));
        Guid issues, inventory, issue, stock, stocktake, proposal;
        JsonElement originalIssue, oldRevision, originalInventory, originalStock, originalStocktake;
        await using (var host = fixture.OpenHost(false))
        {
            issues = await Activate(host, Example("issue-tracker"));
            inventory = await Activate(host, Example("inventory"));
            using var lukas = host.As("lukas", "issue-admins", "issue-editors", "inventory-admins",
                "inventory-counters");
            issue = await IssueInReview(lukas, issues);
            originalIssue = await lukas.GetFromJsonAsync<JsonElement>(DocumentUrl(issues, issue));
            oldRevision = await lukas.GetFromJsonAsync<JsonElement>(DocumentUrl(issues, issue) + "/revisions/3");
            var west = await CreateDocument(lukas, inventory, "warehouse", new { name = "West" });
            var pencil = await CreateDocument(lukas, inventory, "product", new { name = "Pencil" });
            stock = await CreateDocument(lukas, inventory, "stock",
                new { warehouse = west, product = pencil, quantity = 12 });
            stocktake = await CreateDocument(lukas, inventory, "stocktake", new { stock });
            await Transition(lukas, DocumentUrl(inventory, stocktake), "submit", 1);
            originalInventory = await lukas.GetFromJsonAsync<JsonElement>(DefinitionUrl(inventory));
            originalStock = await lukas.GetFromJsonAsync<JsonElement>(DocumentUrl(inventory, stock));
            originalStocktake = await lukas.GetFromJsonAsync<JsonElement>(DocumentUrl(inventory, stocktake));
            Assert.Equal("inReview", String(originalStocktake, "state"));
            Assert.Equal(12, originalStock.GetProperty("fields").GetProperty("quantity").GetInt32());

            using var onlyEditor = host.As("worker", "issue-editors");
            await Error(await onlyEditor.PostAsJsonAsync(ProposalCollection(issues), candidate),
                HttpStatusCode.Forbidden);
            proposal = await StageMigration(lukas, issues, candidate);
            var path = ProposalPath(issues, proposal);
            var unmapped = await lukas.GetFromJsonAsync<JsonElement>(path);
            Assert.Equal(1, unmapped.GetProperty("baseVersion").GetInt32());
            Assert.False(unmapped.GetProperty("ready").GetBoolean());
            var diagnostic = Assert.Single(Diagnostics(unmapped));
            Assert.Equal(issue, diagnostic.GetProperty("documentId").GetGuid());
            Assert.Equal("state_mapping_required", String(diagnostic, "code"));
            Assert.Equal("inReview", String(diagnostic, "fromState"));
            await Error(await lukas.ApplyReviewedAsync(path), HttpStatusCode.Conflict,
                "proposal_blocked");

            using var reviewer = host.As("reviewer", "issue-reviewers");
            var restricted = await reviewer.GetFromJsonAsync<JsonElement>(path);
            Assert.False(restricted.GetProperty("ready").GetBoolean());
            Assert.Empty(Diagnostics(restricted));
            Assert.DoesNotContain(issue.ToString(), restricted.GetRawText());
            Assert.DoesNotContain("ISS-1", restricted.GetRawText());
            await Error(
                await reviewer.PutReviewedAsync(path + "/mappings", new { mappings = new[] { ReviewStateMapping } }),
                HttpStatusCode.Forbidden);
            await Error(await lukas.PutReviewedAsync(path + "/mappings", new
            {
                mappings = new[]
                {
                    new { typeId = "issue", from = "inReview", to = "missing" }
                }
            }), HttpStatusCode.UnprocessableEntity);
            await SaveReviewMapping(lukas, path);
            Assert.True(JsonElement.DeepEquals(originalIssue,
                await lukas.GetFromJsonAsync<JsonElement>(DocumentUrl(issues, issue))));
            Assert.Equal(1,
                (await lukas.GetFromJsonAsync<JsonElement>(DefinitionUrl(issues))).GetProperty("version").GetInt32());
        }

        await using var restarted = fixture.OpenHost(false);
        restarted.Bind(issues, "issue-review", "issue-reporting");
        using var operatorClient = restarted.As("migration-operator", "issue-admins", "issue-editors",
            "inventory-admins", "inventory-counters");
        var proposalPath = ProposalPath(issues, proposal);
        var saved = await operatorClient.GetFromJsonAsync<JsonElement>(proposalPath);
        Assert.True(saved.GetProperty("ready").GetBoolean());
        Assert.Equal("awaitingApproval", String(Assert.Single(saved.GetProperty("mappings").EnumerateArray()), "to"));
        var mapped = Assert.Single(Diagnostics(saved));
        Assert.Equal("state_mapped", String(mapped, "code"));
        Assert.Equal(issue, mapped.GetProperty("documentId").GetGuid());

        // Two operators can race an explicit apply. Only one version, revision and audit entry may commit.
        var revision = saved.GetProperty("revision").GetString()!;
        var applications = await Task.WhenAll(operatorClient.ApplyReviewedAsync(proposalPath, revision: revision),
            operatorClient.ApplyReviewedAsync(proposalPath, revision: revision));
        using var applied = Assert.Single(applications, response => response.StatusCode == HttpStatusCode.OK);
        using var repeated = Assert.Single(applications, response => response.StatusCode == HttpStatusCode.PreconditionFailed);
        Assert.Equal(2,
            (await applied.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("activeVersion").GetInt32());
        var active = await operatorClient.GetFromJsonAsync<JsonElement>(DefinitionUrl(issues));
        Assert.Equal(2, active.GetProperty("version").GetInt32());
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(candidate),
            active.GetProperty("definition")));
        var issueUrl = DocumentUrl(issues, issue);
        var migrated = await operatorClient.GetFromJsonAsync<JsonElement>(issueUrl);
        Assert.Equal(issue, migrated.GetProperty("documentId").GetGuid());
        Assert.Equal(String(originalIssue, "number"), String(migrated, "number"));
        Assert.Equal("awaitingApproval", String(migrated, "state"));
        Assert.Equal(4, Revision(migrated));
        Assert.True(JsonElement.DeepEquals(originalIssue.GetProperty("fields"), migrated.GetProperty("fields")));
        Assert.True(JsonElement.DeepEquals(oldRevision,
            await operatorClient.GetFromJsonAsync<JsonElement>(issueUrl + "/revisions/3")));
        var history = await operatorClient.GetFromJsonAsync<JsonElement>(issueUrl + "/history");
        Assert.Equal(4, history.GetArrayLength());
        Assert.Equal("inReview", String(history[3], "fromState"));
        Assert.Equal("awaitingApproval", String(history[3], "toState"));
        Assert.Equal("migration-operator", String(history[3], "actorSubject"));
        Assert.Equal("migration", String(history[3], "action"));
        await using var observer = new NpgsqlConnection(fixture.ConnectionString);
        await observer.OpenAsync();
        await using var audit = new NpgsqlCommand("""
                                                  SELECT actor_subject FROM workspace_history
                                                  WHERE workspace_id = $1 AND proposal_id = $2 AND version = 2 AND action = 'definition_migrated'
                                                  """, observer);
        audit.Parameters.AddWithValue(issues);
        audit.Parameters.AddWithValue(proposal);
        await using var entries = await audit.ExecuteReaderAsync();
        Assert.True(await entries.ReadAsync());
        Assert.Equal("migration-operator", entries.GetString(0));
        Assert.False(await entries.ReadAsync());

        await Transition(operatorClient, issueUrl, "resume", 4);
        Assert.True(JsonElement.DeepEquals(originalInventory,
            await operatorClient.GetFromJsonAsync<JsonElement>(DefinitionUrl(inventory))));
        Assert.True(JsonElement.DeepEquals(originalStock,
            await operatorClient.GetFromJsonAsync<JsonElement>(DocumentUrl(inventory, stock))));
        Assert.True(JsonElement.DeepEquals(originalStocktake,
            await operatorClient.GetFromJsonAsync<JsonElement>(DocumentUrl(inventory, stocktake))));
    }

    private static string DefinitionUrl(Guid workspace)
    {
        return $"/api/workspaces/{workspace}/definition";
    }

    private static string ProposalCollection(Guid workspace)
    {
        return $"/api/workspaces/{workspace}/proposals";
    }

    private static string ProposalPath(Guid workspace, Guid proposal)
    {
        return $"{ProposalCollection(workspace)}/{proposal}";
    }

    private static JsonNode RenameReview(JsonNode original)
    {
        var copy = original.DeepClone();
        var workflow = copy["documentTypes"]!["issue"]!["workflow"]!;
        var states = workflow["states"]!.AsObject();
        states.Remove("inReview");
        states["awaitingApproval"] = "Awaiting Approval";
        var permitted = copy["documentTypes"]!["issue"]!["fields"]!["resolution"]!["editStates"]!.AsArray();
        permitted[permitted.IndexOf(permitted.Single(s => s!.GetValue<string>() == "inReview"))] = "awaitingApproval";
        workflow["transitions"]!["review"]!["to"] = "awaitingApproval";
        workflow["transitions"]!["resume"]!["from"] = "awaitingApproval";
        return copy;
    }

    private static async Task<Guid> IssueInReview(HttpClient editor, Guid workspace)
    {
        var issue = await CreateIssue(editor, workspace, "Confidential review title");
        var path = DocumentUrl(workspace, issue);
        await Transition(editor, path, "start", 1);
        await Transition(editor, path, "review", 2);
        return issue;
    }

    private static async Task<Guid> CreateDocument(HttpClient caller, Guid workspace, string typeId, object fields)
    {
        var created = await Write(caller, HttpMethod.Post, DocumentsUrl(workspace), new { typeId, fields },
            HttpStatusCode.Created);
        return created.GetProperty("documentId").GetGuid();
    }

    private static async Task<Guid> StageMigration(HttpClient caller, Guid workspace, JsonNode candidate)
    {
        var result = await Write(caller, HttpMethod.Post, ProposalCollection(workspace), candidate,
            HttpStatusCode.Created);
        return result.GetProperty("proposalId").GetGuid();
    }

    private static async Task SaveReviewMapping(HttpClient caller, string proposalPath)
    {
        using var result = await caller.PutReviewedAsync(proposalPath + "/mappings",
            new { mappings = new[] { ReviewStateMapping } });
        Assert.True(result.StatusCode == HttpStatusCode.NoContent, await result.Content.ReadAsStringAsync());
    }

    private static JsonElement[] Diagnostics(JsonElement preview)
    {
        return preview.GetProperty("diagnostics").EnumerateArray().ToArray();
    }
}
