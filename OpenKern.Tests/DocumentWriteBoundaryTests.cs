using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task FailedRestoreProtectsFieldsHiddenInTheArchiveUntilCorrectionsCommit()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var resolution = definition["documentTypes"]!["issue"]!["fields"]!["resolution"]!;
        resolution["readStates"] = new JsonArray("inProgress");
        var workspace = await Activate(host, definition);
        using var editor = host.As("steward", "issue-editors", "issue-admins", "issue-restorers");
        var id = await CreateIssue(editor, workspace, "Archived before the requirement");
        var url = DocumentUrl(workspace, id);
        await Write(editor, HttpMethod.Post, url + "/archive", new { expectedRevision = 1 }, HttpStatusCode.OK);
        resolution["required"] = true;
        var proposal = ProposalPath(workspace, await StageMigration(editor, workspace, definition));
        await Write(editor, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);

        using var failure =
            await editor.PostAsJsonAsync(url + "/restore", new { expectedRevision = 2, state = "inProgress" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, failure.StatusCode);
        var problem = await failure.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("validation_failed", String(problem, "code"));
        Assert.DoesNotContain("resolution", problem.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.True((await editor.GetFromJsonAsync<JsonElement>(url)).GetProperty("archived").GetBoolean());
        await Write(editor, HttpMethod.Post, url + "/restore", new
        {
            expectedRevision = 2, state = "inProgress",
            fields = new { resolution = "Supplied on restore" }
        }, HttpStatusCode.OK);
        Assert.Equal("Supplied on restore",
            String((await editor.GetFromJsonAsync<JsonElement>(url)).GetProperty("fields"), "resolution"));
    }

    [Fact]
    public async Task OptionalKeysReserveOnlyCompleteValuesAndQuantitiesRetainExactPrecisionAcrossRetries()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var issue = definition["documentTypes"]!["issue"]!;
        issue["fields"]!["code"] = JsonNode.Parse("""{"label":"External code","type":"text"}""");
        issue["fields"]!["amount"] = JsonNode.Parse("""{"label":"Amount","type":"quantity"}""");
        issue["unique"] = JsonNode.Parse("""[["code"],["assignee","amount"]]""");
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors");
        var first = await CreateDocument(editor, workspace, "issue",
            new { title = "First", code = " ", assignee = "lia" });
        var second = await CreateDocument(editor, workspace, "issue",
            new { title = "Second", code = " ", assignee = "lia" });
        var firstUrl = DocumentUrl(workspace, first);
        var secondUrl = DocumentUrl(workspace, second);
        var key = Guid.NewGuid();

        static JsonElement Patch(string json)
        {
            return JsonSerializer.Deserialize<JsonElement>(json);
        }

        var tooPrecise = Patch("""{"expectedRevision":1,"fields":{"amount":0.00000000000000000000000000001}}""");
        await Error(await Send(editor, HttpMethod.Patch, firstUrl, tooPrecise, key), HttpStatusCode.UnprocessableEntity,
            "invalid_field");
        var precise = Patch("""{"expectedRevision":1,"fields":{"amount":1e-28,"code":"shared"}}""");
        var receipt = await Write(editor, HttpMethod.Patch, firstUrl, precise, HttpStatusCode.OK, key);
        var equivalent =
            Patch("""{"fields":{"code":"shared","amount":0.00000000000000000000000000010},"expectedRevision":1}""");
        Assert.True(JsonElement.DeepEquals(receipt,
            await Write(editor, HttpMethod.Patch, firstUrl, equivalent, HttpStatusCode.OK, key)));
        var fields = (await editor.GetFromJsonAsync<JsonElement>(firstUrl)).GetProperty("fields");
        Assert.Equal(0.0000000000000000000000000001m, fields.GetProperty("amount").GetDecimal());
        await Error(await editor.PatchAsJsonAsync(secondUrl, new { fields = new { code = "shared" } }),
            HttpStatusCode.Conflict, "unique_conflict");
        var sameAmount = Patch("""{"expectedRevision":1,"fields":{"amount":0.0000000000000000000000000001}}""");
        await Error(await editor.PatchAsJsonAsync(secondUrl, sameAmount), HttpStatusCode.Conflict, "unique_conflict");
        await Write(editor, HttpMethod.Patch, firstUrl,
            Patch("""{"expectedRevision":2,"fields":{"assignee":null,"code":null}}"""), HttpStatusCode.OK);
        await Write(editor, HttpMethod.Patch, secondUrl, equivalent, HttpStatusCode.OK);
        Assert.Equal(2, Revision(await editor.GetFromJsonAsync<JsonElement>(secondUrl)));
    }

    [Fact]
    public async Task NumberSequencesStayPerTypeAndSkipOnlyReservedWorkspaceNumbers()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var workspace = await Activate(host, definition);
        using var editor = host.As("owner", "issue-editors", "issue-admins");
        using var deleter = host.As("eraser", "issue-deleters");

        async Task<Guid> CreateNumbered(HttpClient client, string type, object fields, string number)
        {
            var id = await CreateDocument(client, workspace, type, fields);
            var saved = await client.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, id));
            Assert.Equal(number, String(saved, "number"));
            return id;
        }

        var firstProject = await CreateNumbered(editor, "project", new { name = "First" }, "PRJ-1");
        var firstIssue = await CreateNumbered(editor, "issue", new { title = "One" }, "ISS-1");
        await CreateNumbered(editor, "issue", new { title = "Two" }, "ISS-2");
        await CreateNumbered(editor, "issue", new { title = "Three" }, "ISS-3");
        definition["documentTypes"]!["issue"]!["numberPrefix"] = "PRJ-";
        definition["documentTypes"]!["note"] = definition["documentTypes"]!["project"]!.DeepClone();
        definition["roles"]!["editor"]!["documents"]!["note"] = JsonNode.Parse("""{"actions":["create","read"]}""");
        var proposal = ProposalPath(workspace, await StageMigration(editor, workspace, definition));
        await Write(editor, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);

        await CreateNumbered(editor, "issue", new { title = "Four" }, "PRJ-4");
        await CreateNumbered(editor, "project", new { name = "Second" }, "PRJ-2");
        await CreateNumbered(editor, "project", new { name = "Third" }, "PRJ-3");
        var projectUrl = DocumentUrl(workspace, firstProject);
        await Write(editor, HttpMethod.Post, projectUrl + "/archive", new { }, HttpStatusCode.OK);
        await Write(deleter, HttpMethod.Post, projectUrl + "/delete", new { expectedRevision = 2 }, HttpStatusCode.OK);
        await CreateNumbered(editor, "note", new { name = "New" }, "PRJ-5");
        Assert.Equal(firstIssue,
            (await editor.GetFromJsonAsync<JsonElement>(DocumentsUrl(workspace) + "/by-number?number=ISS-1"))
            .GetProperty("documentId").GetGuid());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingTransitionFieldIsIdentifiedOnlyWhenBothDocumentAndFieldAreReadable(bool readDocument)
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        if (readDocument)
            definition["documentTypes"]!["issue"]!["fields"]!["resolution"]!["readRoles"] = new JsonArray("editor");
        else definition["roles"]!["closer"]!["documents"]!["issue"]!.AsObject().Remove("actions");
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors");
        using var closer = host.As("closer", "issue-closers");
        var issue = await CreateIssue(editor, workspace, "Needs a decision");
        var url = DocumentUrl(workspace, issue);
        await Transition(editor, url, "start", 1);
        using var failed = await closer.PostAsJsonAsync(url + "/transitions/close", new { expectedRevision = 2 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, failed.StatusCode);
        var problem = await failed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("validation_failed", String(problem, "code"));
        Assert.DoesNotContain("resolution", problem.GetRawText(), StringComparison.OrdinalIgnoreCase);
        await Error(await editor.PostAsJsonAsync(url + "/transitions/close", new { expectedRevision = 2 }),
            HttpStatusCode.UnprocessableEntity, "required_field");
        Assert.Equal(2, Revision(await editor.GetFromJsonAsync<JsonElement>(url)));
    }
}