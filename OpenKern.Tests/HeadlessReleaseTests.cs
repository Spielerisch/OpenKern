using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task HeadlessReleaseRunsBothShippedApplicationsAfterRestart()
    {
        await using var issueReceiver = await WorkflowReceiver.Start();
        await using var stockReceiver = await WorkflowReceiver.Start();
        Guid issues, inventory, project, issue, otherIssue, stock, stocktake;
        await using (var host = fixture.OpenHost(false))
        {
            using var creator = host.As("contributor", "workspace-creators");
            var issueProposal = await StageShippedDefinition(creator, "issue-tracker");
            var inventoryProposal = await StageShippedDefinition(creator, "inventory");
            issues = issueProposal.Workspace;
            inventory = inventoryProposal.Workspace;
            ConfigureReleaseReceivers(host, issues, issueReceiver, inventory, stockReceiver);
            foreach (var proposal in new[] { issueProposal, inventoryProposal })
            {
                Assert.True((await creator.GetFromJsonAsync<JsonElement>(proposal.Path)).GetProperty("ready")
                    .GetBoolean());
                var activated = await Write(creator, HttpMethod.Post, proposal.Path + "/apply", new { },
                    HttpStatusCode.OK);
                Assert.Equal(1, activated.GetProperty("activeVersion").GetInt32());
            }

            using var author = host.As("author", "issue-editors");
            project = await CreateDocument(author, issues, "project", new { name = "Customer portal" });
            issue = await CreateDocument(author, issues, "issue",
                new { title = "Repair login", assignee = "lukas", project });
            otherIssue = await CreateDocument(author, issues, "issue",
                new { title = "Update help", assignee = "mira", project });
            using var counter = host.As("counter", "inventory-counters");
            var warehouse = await CreateDocument(counter, inventory, "warehouse", new { name = "West" });
            var product = await CreateDocument(counter, inventory, "product", new { name = "Pencil" });
            stock = await CreateDocument(counter, inventory, "stock", new { warehouse, product, quantity = 12 });
            stocktake = await CreateDocument(counter, inventory, "stocktake", new { stock, count = 10 });
        }

        await using var restarted = fixture.OpenHost();
        ConfigureReleaseReceivers(restarted, issues, issueReceiver, inventory, stockReceiver);
        using var lukas = restarted.As("lukas", "issue-editors");
        using var assigned = restarted.As("lukas", "issue-assignees");
        using var checker = restarted.As("issue-checker", "issue-services");
        var projectPath = DocumentUrl(issues, project);
        Assert.Equal("Customer portal",
            String((await lukas.GetFromJsonAsync<JsonElement>(projectPath)).GetProperty("fields"), "name"));
        var incoming =
            await lukas.GetFromJsonAsync<JsonElement>(projectPath + "/incoming?ownerType=issue&field=project");
        Assert.True(incoming.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("documentId").GetGuid())
            .ToHashSet().SetEquals([issue, otherIssue]));
        await AssertViewPage(assigned, ViewUrl(issues, "myOpenIssues"), 1, issue);
        var issuePath = DocumentUrl(issues, issue);
        await Transition(lukas, issuePath, "start", 1);
        var close = await Write(lukas, HttpMethod.Post, issuePath + "/transitions/close",
            new { expectedRevision = 2, fields = new { resolution = "Repaired the session" } },
            HttpStatusCode.Accepted);
        var check = await issueReceiver.NextCheck();
        var proposed = await checker.GetFromJsonAsync<JsonElement>($"/api/workspaces/{issues}/checks/{check.Id}");
        Assert.Equal(close.GetProperty("attemptId").GetGuid(), proposed.GetProperty("attemptId").GetGuid());
        Assert.Equal("Repaired the session", String(proposed.GetProperty("fields"), "resolution"));
        Assert.Equal("inProgress", String(await lukas.GetFromJsonAsync<JsonElement>(issuePath), "state"));
        check.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        var notice = await issueReceiver.NextNotification();
        Assert.Equal(issue, notice.GetProperty("documentId").GetGuid());
        var closed = await checker.GetFromJsonAsync<JsonElement>(issuePath + "/revisions/" + Revision(notice));
        Assert.Equal("close", String(closed, "transactionId"));
        Assert.Equal("done", String(closed, "toState"));
        Assert.Equal("lukas", String(closed, "actorSubject"));
        Assert.Equal("Repaired the session",
            String(closed.GetProperty("changes").GetProperty("resolution"), "newValue"));
        await AssertViewPage(assigned, ViewUrl(issues, "myOpenIssues"), 0);
        await AssertViewPage(lukas, ViewUrl(issues, "openIssues"), 1, otherIssue);

        using var supervisor = restarted.As("counter", "inventory-counters");
        using var reconciler = restarted.As("reconciler", "inventory-services");
        var countPath = DocumentUrl(inventory, stocktake);
        await Transition(supervisor, countPath, "submit", 1);
        await Transition(supervisor, countPath, "approve", 2);
        var approvedNotice = await stockReceiver.NextNotification();
        Assert.Equal(stocktake, approvedNotice.GetProperty("documentId").GetGuid());
        var approved =
            await reconciler.GetFromJsonAsync<JsonElement>(countPath + "/revisions/" + Revision(approvedNotice));
        Assert.Equal("approve", String(approved, "transactionId"));
        Assert.Equal(stock, approved.GetProperty("fields").GetProperty("stock").GetGuid());
        var counted = approved.GetProperty("fields").GetProperty("count").GetDecimal();
        var stockPath = DocumentUrl(inventory, stock);
        var before = await reconciler.GetFromJsonAsync<JsonElement>(stockPath);
        Assert.Equal(12m, before.GetProperty("fields").GetProperty("quantity").GetDecimal());
        Assert.Equal(10m, counted);
        await Write(reconciler, HttpMethod.Patch, stockPath,
            new { expectedRevision = Revision(before), fields = new { quantity = counted } }, HttpStatusCode.OK,
            Guid.NewGuid());
        var row = Assert.Single(await AssertViewPage(supervisor, ViewUrl(inventory, "stockOnHand"), 1, stock));
        Assert.Equal(10m, row.GetProperty("fields").GetProperty("quantity").GetDecimal());
    }

    private static async Task<(Guid Workspace, string Path)> StageShippedDefinition(HttpClient creator, string example)
    {
        var staged = await Write(creator, HttpMethod.Post, "/api/workspaces", Example(example), HttpStatusCode.Created);
        var workspace = staged.GetProperty("workspaceId").GetGuid();
        var path = ProposalPath(workspace, staged.GetProperty("proposalId").GetGuid());
        var preview = await creator.GetFromJsonAsync<JsonElement>(path);
        Assert.False(preview.GetProperty("ready").GetBoolean());
        Assert.NotEmpty(preview.GetProperty("missingDestinations").EnumerateArray());
        return (workspace, path);
    }

    private static void ConfigureReleaseReceivers(WorkspaceApiHost host, Guid issues, WorkflowReceiver checker,
        Guid inventory, WorkflowReceiver stock)
    {
        var config = host.Services.GetRequiredService<IConfiguration>();
        config[$"Destinations:{issues}:issue-review:Endpoint"] = checker.BaseAddress + "/check";
        config[$"Destinations:{issues}:issue-review:ReceiverSubject"] = "issue-checker";
        config[$"Destinations:{issues}:issue-reporting:Endpoint"] = checker.BaseAddress + "/notify";
        config[$"Destinations:{inventory}:inventory-service:Endpoint"] = stock.BaseAddress + "/notify";
    }
}