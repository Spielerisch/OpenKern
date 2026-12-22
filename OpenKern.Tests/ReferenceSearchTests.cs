using System.Net;
using System.Text.Json.Nodes;
using OpenKern.Client.Components.DocumentsAndRelationships.Documents.DataAccess;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task ReferenceSearchMatchesOnlyReadableLabelsAndNumbersWithoutConfiguredSearchFields()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("inventory");
        definition["documentTypes"]!["stock"]!["numberPrefix"] = "STK-";
        var workspace = await Activate(host, definition);
        using var counter = host.As("counter", "inventory-counters");
        using var receiver = host.As("receiver", "inventory-services");
        counter.BaseAddress = new Uri(counter.BaseAddress!, "api/");
        var client = new DocumentWorkspaceClient(counter);
        var warehouse = await CreateDocument(counter, workspace, "warehouse", new { name = "West" });
        var product = await CreateDocument(counter, workspace, "product", new { name = "Tape 50%_A&B" });
        await CreateDocument(counter, workspace, "product", new { name = "Tape 50xxxZA&B" });
        var stock = await CreateDocument(counter, workspace, "stock", new { warehouse, product, quantity = 4 });

        var matches = await client.ListAsync(workspace, "product", 0, [], default, referenceText: "50%_a&b");
        Assert.Equal(product, Assert.Single(matches.Items).DocumentId);
        await AssertViewPage(counter, DocumentsUrl(workspace) + "?typeId=product&text=Tape", 0);

        var choices = DocumentsUrl(workspace) + "?typeId=stock&referenceText=";
        await AssertViewPage(counter, choices + "tApE", 1, stock);
        await AssertViewPage(receiver, choices + "tApE", 0);
        await AssertViewPage(receiver, choices + "stk-1", 1, stock);
    }

    [Fact]
    public async Task ReferenceSearchIgnoresDisplayValuesHiddenByRoleOrState()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var issue = definition["documentTypes"]!["issue"]!;
        issue["displayField"] = "resolution";
        issue["fields"]!["resolution"]!["readStates"] = new JsonArray("todo");
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors");
        using var assignee = host.As("mia", "issue-assignees");
        var id = await CreateDocument(editor, workspace, "issue",
            new { title = "Public", resolution = "Sensitive", assignee = "mia" });

        var choices = DocumentsUrl(workspace) + "?typeId=issue&referenceText=";
        await AssertViewPage(editor, choices + "sensitive", 1, id);
        await AssertViewPage(assignee, choices + "sensitive", 0);
        await AssertViewPage(assignee, choices + "ISS-1", 1, id);
        await Transition(editor, DocumentUrl(workspace, id), "start", 1);
        await AssertViewPage(editor, choices + "sensitive", 0);
    }

    [Fact]
    public async Task ReferenceSearchFiltersActiveReadableAndEligibleRecordsBeforePaging()
    {
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, Example("issue-tracker"));
        using var editor = host.As("editor", "issue-editors");
        using var reader = host.As("mia", "issue-assignees");
        Task<Guid> Issue(string title, string assignee = "mia") =>
            CreateDocument(editor, workspace, "issue", new { title, assignee });

        var started = await Issue("Check in progress");
        await Transition(editor, DocumentUrl(workspace, started), "start", 1);
        var archived = await Issue("Old check");
        await Write(editor, HttpMethod.Post, DocumentUrl(workspace, archived) + "/archive", new { }, HttpStatusCode.OK);
        await Issue("Private check", "someone-else");
        await Issue("Other task");
        var expected = new[] { await Issue("Check totals"), await Issue("Double-check tax") }.Order().ToArray();

        var url = DocumentsUrl(workspace) + "?typeId=issue&states=todo&referenceText=check&limit=1";
        await AssertViewPage(reader, url, 2, expected[0]);
        await AssertViewPage(reader, url + "&offset=1", 2, expected[1]);
        await AssertViewPage(reader, url + "&offset=2", 2);
    }
}
