using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using OpenKern.Client.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task ClosedProjectsKeepExistingIssuesAndRejectNewOnesUntilReopened()
    {
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, Example("issue-tracker"));
        using var editor = host.As("editor", "issue-editors");
        var project = await CreateDocument(editor, workspace, "project", new { name = "Billing" });
        var url = DocumentUrl(workspace, project);
        var issues = url + "/incoming?ownerType=issue&field=project";
        var first = await CreateDocument(editor, workspace, "issue", new { title = "Fix rounding", project });

        await Transition(editor, url, "close", 1);
        var relationships = await editor.GetFromJsonAsync<IncomingRelationship[]>(url + "/incoming/relationships");
        Assert.False(Assert.Single(relationships!).CanCreate);
        var fields = new { title = "Review totals", project };
        await Error(await editor.PostAsJsonAsync(DocumentsUrl(workspace), new { typeId = "issue", fields }),
            HttpStatusCode.UnprocessableEntity, "invalid_reference");
        await AssertIncoming(editor, issues, first);

        await Transition(editor, url, "reopen", 2);
        var second = await CreateDocument(editor, workspace, "issue", fields);
        await AssertIncoming(editor, issues, first, second);
    }

    [Fact]
    public async Task IncomingProjectDiscoveryHonorsParentFieldAndIndividualIssueGrants()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors", "issue-admins");
        using var guest = host.As("guest");
        var project = await CreateDocument(editor, workspace, "project", new { name = "Billing" });
        var issue = await CreateDocument(editor, workspace, "issue", new { title = "Reconcile", project });
        var root = DocumentUrl(workspace, project) + "/incoming";
        await Error(await guest.GetAsync(root + "/relationships"), HttpStatusCode.Forbidden);
        await GrantIncomingRead(editor, workspace, project, "guest");
        Assert.Empty((await guest.GetFromJsonAsync<IncomingRelationship[]>(root + "/relationships"))!);
        await GrantIncomingRead(editor, workspace, issue, "guest");
        var descriptor =
            Assert.Single((await guest.GetFromJsonAsync<IncomingRelationship[]>(root + "/relationships"))!);
        Assert.Equal("issue", descriptor.OwnerType);
        Assert.Equal("project", descriptor.Field.FieldId);
        Assert.False(descriptor.CanCreate);
        var page = await guest.GetFromJsonAsync<IncomingDocumentPage>(root + "?ownerType=issue&field=project");
        var item = Assert.Single(page!.Items);
        Assert.Equal("Reconcile", item.Label);
        Assert.False(item.CanMove);
        Assert.True(Assert.Single((await editor.GetFromJsonAsync<IncomingRelationship[]>(root + "/relationships"))!)
            .CanCreate);
        var movedPage = await editor.GetFromJsonAsync<IncomingDocumentPage>(root + "?ownerType=issue&field=project");
        Assert.True(Assert.Single(movedPage!.Items).CanMove);
        await Transition(editor, DocumentUrl(workspace, issue), "start", 1);
        await Write(editor, HttpMethod.Post, DocumentUrl(workspace, issue) + "/transitions/close",
            new { expectedRevision = 2, fields = new { resolution = "Ready" } }, HttpStatusCode.Accepted);
        movedPage = await editor.GetFromJsonAsync<IncomingDocumentPage>(root + "?ownerType=issue&field=project");
        Assert.False(Assert.Single(movedPage!.Items).CanMove);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("STK-")]
    public async Task IncomingWarehouseClientMovesTheStockOnceAndRefreshesBothLists(string? prefix)
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("inventory");
        if (prefix is not null) definition["documentTypes"]!["stock"]!["numberPrefix"] = prefix;
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "inventory-counters", "inventory-services");
        using var counter = host.As("counter", "inventory-counters");
        editor.BaseAddress = new Uri(editor.BaseAddress!, "api/");
        counter.BaseAddress = new Uri(counter.BaseAddress!, "api/");
        var west = await CreateDocument(editor, workspace, "warehouse", new { name = "West" });
        var east = await CreateDocument(editor, workspace, "warehouse", new { name = "East" });
        var product = await CreateDocument(editor, workspace, "product", new { name = "Paper" });
        var stock = await CreateDocument(editor, workspace, "stock", new { warehouse = west, product, quantity = 4 });
        var client = new DocumentWorkspaceClient(editor);
        var ct = CancellationToken.None;
        var relation = Assert.Single(await client.RelationshipsAsync(workspace, west, ct));
        Assert.Equal("warehouse", relation.Field.TargetType);
        var item = Assert.Single((await client.MembersAsync(workspace, west, relation, 0, ct)).Items);
        Assert.True(item.CanMove);
        Assert.Equal(prefix is null ? null : "STK-1", item.Number);
        Assert.Equal("Paper", item.Label);
        Assert.False(Assert
            .Single((await new DocumentWorkspaceClient(counter).MembersAsync(workspace, west, relation, 0, ct)).Items)
            .CanMove);
        var cmd = new MoveReferenceRequest(relation.OwnerType, relation.Field.FieldId, stock, east, item.Revision);
        var key = Guid.NewGuid();
        var move = await client.MoveAsync(workspace, west, cmd, key, ct);
        Assert.Equal(2, move.Revision);
        Assert.Equal(move, await client.MoveAsync(workspace, west, cmd, key, ct));
        Assert.Equal("stale_revision", (await Assert.ThrowsAsync<DocumentRequestException>(() =>
            client.MoveAsync(workspace, west, cmd, Guid.NewGuid(), ct))).Code);
        Assert.Equal(0, (await client.MembersAsync(workspace, west, relation, 0, ct)).Total);
        Assert.Equal(2, Assert.Single((await client.MembersAsync(workspace, east, relation, 0, ct)).Items).Revision);
        Assert.Equal(east, (await client.OpenAsync(workspace, stock, ct)).Fields.GetProperty("warehouse").GetGuid());
        Assert.Equal(1, (await client.OpenAsync(workspace, west, ct)).Revision);
        Assert.Equal(1, (await client.OpenAsync(workspace, east, ct)).Revision);
    }

    [Fact]
    public async Task ProjectListsCountOnlyVisibleIssuesAndRetryOneMoveAfterRestart()
    {
        Guid workspace, first, second, moved, stayed;
        var key = Guid.NewGuid();
        JsonElement receipt;
        await using (var host = fixture.OpenHost(false))
        {
            var definition = Example("issue-tracker");
            definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
            definition["documentTypes"]!["issue"]!["fields"]!["project"]!["readRoles"] =
                new JsonArray("editor", "reviewer");
            workspace = await Activate(host, definition);
            using var lukas = host.As("lukas", "issue-admins", "issue-editors");
            using var colleague = host.As("colleague", "issue-reviewers");
            using var hiddenField = host.As("closer", "issue-closers");
            first = await CreateDocument(lukas, workspace, "project", new { name = "A" });
            second = await CreateDocument(lukas, workspace, "project", new { name = "B" });
            moved = await CreateDocument(lukas, workspace, "issue", new { title = "Move", project = first });
            stayed = await CreateDocument(lukas, workspace, "issue", new { title = "Stay", project = first });
            var archived = await CreateDocument(lukas, workspace, "issue", new { title = "Archived", project = first });
            await Write(lukas, HttpMethod.Post, DocumentUrl(workspace, archived) + "/archive", new { },
                HttpStatusCode.OK);
            var from = DocumentUrl(workspace, first) + "/incoming";
            var to = DocumentUrl(workspace, second) + "/incoming";
            const string list = "?ownerType=issue&field=project";
            await GrantIncomingRead(lukas, workspace, moved, "colleague");
            await Error(await colleague.GetAsync(from + list), HttpStatusCode.Forbidden);
            await GrantIncomingRead(lukas, workspace, first, "colleague");
            await GrantIncomingRead(lukas, workspace, second, "colleague");
            await GrantIncomingRead(lukas, workspace, first, "closer");
            await Error(await hiddenField.GetAsync(from + list), HttpStatusCode.Forbidden);
            await AssertIncoming(colleague, from + list, moved);
            await AssertIncoming(colleague, to + list);
            await AssertIncoming(lukas, from + list, moved, stayed);
            await Error(await lukas.GetAsync(from + list + "&offset=-1"), HttpStatusCode.BadRequest, "invalid_page");
            await Error(await lukas.GetAsync(from + list + "&limit=101"), HttpStatusCode.BadRequest, "invalid_page");
            var firstPage = await lukas.GetFromJsonAsync<JsonElement>(from + list + "&limit=1");
            var nextPage = await lukas.GetFromJsonAsync<JsonElement>(from + list + "&limit=1&offset=1");
            Assert.Equal(2, nextPage.GetProperty("total").GetInt64());
            var row = Assert.Single(firstPage.GetProperty("items").EnumerateArray());
            Assert.StartsWith("ISS-", String(row, "number"));
            Assert.Equal("todo", String(row, "state"));
            Assert.Equal(1, Revision(row));
            Assert.False(row.TryGetProperty("fields", out _));
            Assert.NotEqual(row.GetProperty("documentId").GetGuid(),
                Assert.Single(nextPage.GetProperty("items").EnumerateArray()).GetProperty("documentId").GetGuid());
            var beyond = await colleague.GetFromJsonAsync<JsonElement>(from + list + "&limit=1&offset=1");
            Assert.Empty(beyond.GetProperty("items").EnumerateArray());
            Assert.Equal(1, beyond.GetProperty("total").GetInt64());
            var request = new
            {
                ownerType = "issue", field = "project", documentId = moved, newTargetId = second, expectedRevision = 1
            };
            await Error(await Send(lukas, HttpMethod.Post, from + "/move", new
            {
                ownerType = "issue", field = "project",
                documentId = archived, newTargetId = second
            }), HttpStatusCode.Conflict, "document_archived");
            await Error(await Send(colleague, HttpMethod.Post, from + "/move", request), HttpStatusCode.Forbidden);
            var writes = await Task.WhenAll(
                Write(lukas, HttpMethod.Post, from + "/move", request, HttpStatusCode.OK, key),
                Write(lukas, HttpMethod.Post, from + "/move", request, HttpStatusCode.OK, key));
            receipt = writes[0];
            Assert.True(JsonElement.DeepEquals(receipt, writes[1]));
            Assert.Equal(2, Revision(receipt));
            await AssertIncoming(colleague, from + list);
            await AssertIncoming(colleague, to + list, moved);
            await Error(await Send(lukas, HttpMethod.Post, to + "/move", request, key), HttpStatusCode.Conflict,
                "request_id_reused");
        }

        await using var restarted = fixture.OpenHost(false);
        using var editor = restarted.As("lukas", "issue-editors");
        var replay = await Write(editor, HttpMethod.Post, DocumentUrl(workspace, first) + "/incoming/move", new
        {
            ownerType = "issue", field = "project", documentId = moved, newTargetId = second, expectedRevision = 1
        }, HttpStatusCode.OK, key);
        Assert.True(JsonElement.DeepEquals(receipt, replay));
        await AssertIncoming(editor, DocumentUrl(workspace, first) + "/incoming?ownerType=issue&field=project", stayed);
        await AssertIncoming(editor, DocumentUrl(workspace, second) + "/incoming?ownerType=issue&field=project", moved);
        var url = DocumentUrl(workspace, moved);
        Assert.Equal(second,
            (await editor.GetFromJsonAsync<JsonElement>(url)).GetProperty("fields").GetProperty("project").GetGuid());
        var history = await editor.GetFromJsonAsync<JsonElement>(url + "/history");
        Assert.Equal(2, history.GetArrayLength());
        Assert.Equal("edit", String(history[1], "action"));
        Assert.Equal("lukas", String(history[1], "actorSubject"));
        var delta = history[1].GetProperty("changes").GetProperty("project");
        Assert.Equal(first, delta.GetProperty("oldValue").GetGuid());
        Assert.Equal(second, delta.GetProperty("newValue").GetGuid());
        await using var sql = new NpgsqlConnection(fixture.ConnectionString);
        await sql.OpenAsync();
        await using var check = new NpgsqlCommand("""
                                                  SELECT (fields ->> 'project')::uuid FROM documents WHERE workspace_id = $1 AND document_id = $2 AND revision = 2
                                                  """, sql);
        check.Parameters.AddWithValue(workspace);
        check.Parameters.AddWithValue(moved);
        Assert.Equal(second, (Guid)(await check.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task IncomingMovesRejectIneligibleTargetsAndRequireCurrentMembership()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        definition["roles"]!["limitedEditor"] =
            JsonNode.Parse("""{"documents":{"issue":{"actions":["read","edit"]}}}""");
        definition["claimMappings"]!.AsArray()
            .Add(JsonNode.Parse("""{"claim":"groups","value":"limited-editors","role":"limitedEditor"}"""));
        var workspace = await Activate(host, definition);
        var other = await Activate(host, Example("issue-tracker"));
        using var editor = host.As("editor", "issue-editors", "issue-admins", "issue-deleters");
        using var limited = host.As("limited", "limited-editors");
        var first = await CreateDocument(editor, workspace, "project", new { name = "A" });
        var second = await CreateDocument(editor, workspace, "project", new { name = "B" });
        var issue = await CreateDocument(editor, workspace, "issue", new { title = "Stay in A", project = first });
        var unassigned = await CreateIssue(editor, workspace, "Unassigned");
        var foreign = await CreateDocument(editor, other, "project", new { name = "Other workspace" });
        var closed = await CreateDocument(editor, workspace, "project", new { name = "Closed" });
        await Transition(editor, DocumentUrl(workspace, closed), "close", 1);
        var archived = await CreateDocument(editor, workspace, "project", new { name = "Archived" });
        var archive = DocumentUrl(workspace, archived);
        await Write(editor, HttpMethod.Post, archive + "/archive", new { }, HttpStatusCode.OK);
        await GrantIncomingRead(editor, workspace, first, "limited");
        var move = DocumentUrl(workspace, first) + "/incoming/move";

        object Request(Guid id, Guid destination, long revision = 1)
        {
            return new
            {
                ownerType = "issue", field = "project", documentId = id, newTargetId = destination,
                expectedRevision = revision
            };
        }

        await Error(await Send(limited, HttpMethod.Post, move, Request(issue, second)), HttpStatusCode.Forbidden);
        await Error(await Send(editor, HttpMethod.Post, move, Request(issue, second, 0)), HttpStatusCode.Conflict,
            "stale_revision");
        await Error(
            await Send(editor, HttpMethod.Post, DocumentUrl(workspace, second) + "/incoming/move",
                Request(issue, first)),
            HttpStatusCode.Conflict, "relationship_changed");
        await Error(await Send(editor, HttpMethod.Post, move, Request(unassigned, second)), HttpStatusCode.Conflict,
            "relationship_changed");
        foreach (var invalid in new[] { foreign, closed, archived, issue })
            await Error(await Send(editor, HttpMethod.Post, move, Request(issue, invalid)),
                HttpStatusCode.UnprocessableEntity, "invalid_reference");
        await Write(editor, HttpMethod.Post, archive + "/delete", new { }, HttpStatusCode.OK);
        await Error(await Send(editor, HttpMethod.Post, move, Request(issue, archived)),
            HttpStatusCode.UnprocessableEntity, "invalid_reference");
        await AssertIncoming(editor, DocumentUrl(workspace, first) + "/incoming?ownerType=issue&field=project", issue);
        var history = await editor.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, issue) + "/history");
        Assert.Equal(1, history.GetArrayLength());
        await Write(editor, HttpMethod.Post, DocumentUrl(workspace, first) + "/archive", new { }, HttpStatusCode.OK);
        await AssertIncoming(limited, DocumentUrl(workspace, first) + "/incoming?ownerType=issue&field=project", issue);
        await GrantIncomingRead(editor, workspace, second, "limited");
        await Write(limited, HttpMethod.Post, move, Request(issue, second), HttpStatusCode.OK);
    }

    [Fact]
    public async Task InventoryUsesTheSameIncomingRelationshipAndDocumentUniquenessRules()
    {
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, Example("inventory"));
        using var caller = host.As("counter", "inventory-counters", "inventory-services");
        var west = await CreateDocument(caller, workspace, "warehouse", new { name = "West" });
        var east = await CreateDocument(caller, workspace, "warehouse", new { name = "East" });
        var product = await CreateDocument(caller, workspace, "product", new { name = "Paper" });
        var stock = await CreateDocument(caller, workspace, "stock", new { warehouse = west, product, quantity = 4 });
        var from = DocumentUrl(workspace, west) + "/incoming";
        var to = DocumentUrl(workspace, east) + "/incoming";
        const string list = "?ownerType=stock&field=warehouse";
        await AssertIncoming(caller, from + list, stock);
        await Write(caller, HttpMethod.Post, from + "/move", new
        {
            ownerType = "stock", field = "warehouse",
            documentId = stock, newTargetId = east, expectedRevision = 1
        }, HttpStatusCode.OK);
        var restock = await CreateDocument(caller, workspace, "stock", new { warehouse = west, product, quantity = 2 });
        await Error(await Send(caller, HttpMethod.Post, to + "/move", new
        {
            ownerType = "stock", field = "warehouse",
            documentId = stock, newTargetId = west, expectedRevision = 2
        }), HttpStatusCode.Conflict, "unique_conflict");
        await AssertIncoming(caller, from + list, restock);
        await AssertIncoming(caller, to + list, stock);
    }

    [Fact]
    public async Task IncomingRelationshipsPreserveLiteralDefinitionFieldIds()
    {
        await using var host = fixture.OpenHost(false);
        const string field = "  ";
        var definition = Example("issue-tracker");
        var fields = definition["documentTypes"]!["issue"]!["fields"]!;
        fields[field] = fields["project"]!.DeepClone();
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors");
        var first = await CreateDocument(editor, workspace, "project", new { name = "A" });
        var second = await CreateDocument(editor, workspace, "project", new { name = "B" });
        var issue = await CreateDocument(editor, workspace, "issue",
            new Dictionary<string, object> { ["title"] = "Literal key", [field] = first });
        var list = "/incoming?ownerType=issue&field=" + Uri.EscapeDataString(field);
        await AssertIncoming(editor, DocumentUrl(workspace, first) + list, issue);
        await Write(editor, HttpMethod.Post, DocumentUrl(workspace, first) + "/incoming/move",
            new { ownerType = "issue", field, documentId = issue, newTargetId = second }, HttpStatusCode.OK);
        await AssertIncoming(editor, DocumentUrl(workspace, second) + list, issue);
    }

    [Fact]
    public async Task CompetingUnversionedMovesFromTheSameListCanOnlyMoveTheIssueOnce()
    {
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, Example("issue-tracker"));
        using var editor = host.As("editor", "issue-editors");
        var first = await CreateDocument(editor, workspace, "project", new { name = "A" });
        var second = await CreateDocument(editor, workspace, "project", new { name = "B" });
        var third = await CreateDocument(editor, workspace, "project", new { name = "C" });
        var issue = await CreateDocument(editor, workspace, "issue", new { title = "One move", project = first });
        var move = DocumentUrl(workspace, first) + "/incoming/move";
        var requests = Array.ConvertAll(new[] { second, third }, destination => Send(editor, HttpMethod.Post, move,
            new { ownerType = "issue", field = "project", documentId = issue, newTargetId = destination },
            Guid.NewGuid()));
        var responses = await Task.WhenAll(requests);
        using var winner = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        await Error(Assert.Single(responses, r => r != winner), HttpStatusCode.Conflict, "relationship_changed");
        var history = await editor.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, issue) + "/history");
        Assert.Equal(2, history.GetArrayLength());
        var destination = history[1].GetProperty("fields").GetProperty("project").GetGuid();
        Assert.Equal(responses[0] == winner ? second : third, destination);
    }

    private static async Task AssertIncoming(HttpClient reader, string list, params Guid[] ids)
    {
        var page = await reader.GetFromJsonAsync<JsonElement>(list);
        Assert.Equal(ids.Length, page.GetProperty("total").GetInt64());
        Assert.Equal(ids.Order(),
            page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("documentId").GetGuid()).Order());
    }

    private static async Task GrantIncomingRead(HttpClient manager, Guid workspace, Guid document, string subject)
    {
        using var response = await manager.PutAsJsonAsync(DocumentUrl(workspace, document) + "/read-grants",
            new { issuer = WorkspaceApiHost.Issuer, subject });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }
}
