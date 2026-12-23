using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task McpRequiresAnApiTokenAndHidesGuessedOwnersUntilIndividuallyGranted()
    {
        await using var host = fixture.OpenHost(false);
        host.UseKestrel(0);
        using var wrongAudience = host.WithToken("operator", ["issue-admins"], WorkspaceApiHost.Issuer, "another-api");
        await using var unauthorized = await ConnectMcp(wrongAudience);
        await McpCall(unauthorized, "list_workspaces", new { }, "unauthenticated");

        var model = Example("issue-tracker");
        model["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        var workspaceId = await Activate(host, model);
        using var manager = host.As("operator", "issue-admins", "issue-editors");
        var project = await CreateDocument(manager, workspaceId, "project", new { name = "Public" });
        var issue = await CreateDocument(manager, workspaceId, "issue", new { title = "Private", project });
        await GrantIncomingRead(manager, workspaceId, project, "mcp-guest");
        using var guest = host.As("mcp-guest");
        await using var client = await ConnectMcp(guest);
        var parent = new { workspaceId, documentId = project };
        await McpCall(client, "get_document_history", parent, "forbidden");
        var visible = await McpCall(client, "get_incoming", parent);
        Assert.Empty(visible.GetProperty("relationships").EnumerateArray());
        var guess = new { workspaceId, documentId = project, ownerType = "issue", field = "project" };
        var hidden = await McpCall(client, "get_incoming", guess, "forbidden");
        var missing = await McpCall(client, "get_incoming", guess with { field = "missing" }, "forbidden");
        Assert.True(JsonElement.DeepEquals(hidden, missing));
        await GrantIncomingRead(manager, workspaceId, issue, "mcp-guest");
        var page = await McpCall(client, "get_incoming", guess);
        Assert.Equal(issue, OnlyMcpRow(page).GetProperty("documentId").GetGuid());
    }

    [Fact]
    public async Task McpDiscoversBothApplicationsAndFollowsRelationshipsAndSavedViews()
    {
        await using var host = fixture.OpenHost(false);
        host.UseKestrel(0);
        var issues = await Activate(host, Example("issue-tracker"));
        var inventory = await Activate(host, Example("inventory"));
        using var admin = host.As("owner", "issue-admins", "inventory-admins");
        // Scope discovery to these two workspaces even when the class fixture contains other examples.
        const string subject = "mcp-operator";
        await GrantRole(admin, $"/api/workspaces/{issues}/role-assignments", Binding(subject, "editor"));
        await GrantRole(admin, $"/api/workspaces/{inventory}/role-assignments", Binding(subject, "counter"));
        using var caller = host.As(subject);
        var project = await CreateDocument(caller, issues, "project", new { name = "Customer portal" });
        var issue = await CreateDocument(caller, issues, "issue",
            new { title = "Repair login", project, assignee = subject });
        await CreateIssue(caller, issues, "Update help");
        var warehouse = await CreateDocument(caller, inventory, "warehouse", new { name = "West" });
        foreach (var quantity in new[] { 20, 2, 8 })
        {
            var product = await CreateDocument(caller, inventory, "product", new { name = $"Part {quantity}" });
            await CreateDocument(caller, inventory, "stock", new { warehouse, product, quantity });
        }

        await using var client = await ConnectMcp(caller);
        var catalog = await McpCall(client, "list_workspaces", new { });
        var workspaces = catalog.GetProperty("workspaces").EnumerateArray();
        Assert.True(workspaces.Select(w => w.GetProperty("workspaceId").GetGuid()).ToHashSet()
            .SetEquals([issues, inventory]));
        var summary = await McpCall(client, "describe_workspace", new { workspaceId = issues });
        Assert.Contains(summary.GetProperty("types").EnumerateArray(), t => String(t, "typeId") == "issue");
        Assert.Contains(summary.GetProperty("views").EnumerateArray(), v => String(v, "viewId") == "myOpenIssues");
        var model = await McpCall(client, "describe_document_type", new { workspaceId = issues, typeId = "issue" });
        Assert.Contains(model.GetProperty("states").EnumerateArray(), s => String(s, "stateId") == "todo");
        Assert.Contains(model.GetProperty("fields").EnumerateArray(), f =>
            String(f, "fieldId") == "project" && String(f, "targetType") == "project");

        var mine = await McpCall(client, "query_documents", new { workspaceId = issues, viewId = "myOpenIssues" });
        Assert.Equal(issue, OnlyMcpRow(mine).GetProperty("documentId").GetGuid());
        var record = await McpCall(client, "get_document", new { workspaceId = issues, documentId = issue });
        var transition = Assert.Single(record.GetProperty("capabilities").GetProperty("transitions").EnumerateObject());
        Assert.Equal("start", transition.Name);
        Assert.Equal("inProgress", String(transition.Value, "targetState"));
        Assert.Equal(project, record.GetProperty("fields").GetProperty("project").GetGuid());
        var links = await McpCall(client, "get_incoming", new { workspaceId = issues, documentId = project });
        var link = Assert.Single(links.GetProperty("relationships").EnumerateArray());
        var incoming = await McpCall(client, "get_incoming", new
        {
            workspaceId = issues, documentId = project, ownerType = String(link, "ownerType"),
            field = String(link.GetProperty("field"), "fieldId")
        });
        Assert.Equal(issue, OnlyMcpRow(incoming).GetProperty("documentId").GetGuid());

        var stock = await McpCall(client, "describe_document_type", new { workspaceId = inventory, typeId = "stock" });
        Assert.Contains(stock.GetProperty("fields").EnumerateArray(), f =>
            String(f, "fieldId") == "quantity" && String(f, "type") == "quantity");
        for (var offset = 0; offset < 2; offset++)
        {
            var low = await McpCall(client, "query_documents", new
            {
                workspaceId = inventory, typeId = "stock", columns = new[] { "quantity", "product" },
                filter = new
                {
                    match = "all", conditions = new[] { new { field = "quantity", @operator = "lessThan", value = 10 } }
                },
                sort = new { field = "quantity", direction = "asc" }, offset, limit = 1
            });
            var fields = OnlyMcpRow(low, total: 2).GetProperty("fields");
            var expected = offset == 0 ? 2 : 8;
            Assert.Equal(expected, fields.GetProperty("quantity").GetInt32());
            Assert.Equal($"Part {expected}", String(low.GetProperty("referenceLabels"), String(fields, "product")!));
        }
    }

    [Fact]
    public async Task McpPaginatesSearchResultsAndRejectsOversizedRequests()
    {
        await using var host = fixture.OpenHost(false);
        host.UseKestrel(0);
        var workspaceId = await Activate(host, Example("issue-tracker"));
        using var caller = host.As("reporter", "issue-editors");
        for (var i = 0; i < 51; i++) await CreateIssue(caller, workspaceId, $"Receipt {i:D2}");
        await CreateIssue(caller, workspaceId, "Other");

        await using var client = await ConnectMcp(caller);
        var query = new { workspaceId, viewId = "openIssues", text = "receipt", limit = 50, offset = 0 };
        var first = await McpCall(client, "query_documents", query);
        Assert.Equal(51, first.GetProperty("total").GetInt32());
        Assert.Equal(50, first.GetProperty("items").GetArrayLength());
        var tail = await McpCall(client, "query_documents", query with { offset = 50 });
        Assert.Equal("Receipt 50", String(OnlyMcpRow(tail, total: 51).GetProperty("fields"), "title"));
        await McpCall(client, "query_documents", query with { limit = 51 }, "invalid_arguments");
    }

    [Fact]
    public async Task McpValidatesWritesReplaysReceiptsAndRecordsTheAuthenticatedActor()
    {
        await using var host = fixture.OpenHost(false);
        host.UseKestrel(0);
        var workspaceId = await Activate(host, Example("issue-tracker"));
        using var caller = host.As("maya", "issue-editors");
        await using var client = await ConnectMcp(caller, writes: true);
        var form = await McpCall(client, "describe_document_type", new { workspaceId, typeId = "issue", forCreate = true });
        Assert.Contains(form.GetProperty("fields").EnumerateArray(),
            f => String(f, "fieldId") == "title" && f.GetProperty("required").GetBoolean());
        var create = new { workspaceId, typeId = "issue", fields = new { title = "Fix login" }, requestId = Guid.NewGuid() };
        await McpCall(client, "create_document", new { workspaceId, typeId = "issue", fields = new { }, create.requestId },
            "required_field");
        var receipt = await McpCall(client, "create_document", create);
        var documentId = receipt.GetProperty("documentId").GetGuid();
        Assert.Equal(1, Revision(receipt));
        await McpCall(client, "create_document", create with { fields = new { title = "Different" } }, "request_id_reused");
        var key = new { workspaceId, documentId };
        await McpCall(client, "update_document", new
        {
            workspaceId, documentId, expectedRevision = 1, fields = new { title = false }, requestId = Guid.NewGuid()
        }, "invalid_field");
        var edits = await Task.WhenAll(new[] { "Repair", "Reset" }.Select(title => InvokeMcp(client, "update_document",
            new { workspaceId, documentId, expectedRevision = 1, fields = new { title }, requestId = Guid.NewGuid() })));
        Assert.Equal(2, Revision(Assert.Single(edits, e => e.IsError != true).StructuredContent!.Value));
        Assert.Equal("stale_revision", String(Assert.Single(edits, e => e.IsError == true).StructuredContent!.Value, "code"));
        Assert.True(JsonElement.DeepEquals(receipt, await McpCall(client, "create_document", create)));

        var start = new { workspaceId, documentId, expectedRevision = 2, transition = "start", requestId = Guid.NewGuid() };
        Assert.Equal(3, Revision(await McpCall(client, "execute_transition", start)));
        await McpCall(client, "execute_transition", start with { requestId = Guid.NewGuid() }, "stale_revision");
        await McpCall(client, "execute_transition", start with { requestId = Guid.NewGuid(), expectedRevision = 3 },
            "invalid_transition_state");
        var close = new { workspaceId, documentId, expectedRevision = 3, transition = "close", requestId = Guid.NewGuid() };
        await McpCall(client, "execute_transition", close, "required_field");
        var pending = await McpCall(client, "execute_transition", new
        {
            workspaceId, documentId, close.expectedRevision, close.transition, close.requestId, fields = new { resolution = "Done" }
        });
        Assert.Equal(202, pending.GetProperty("status").GetInt32());
        Assert.NotEqual(Guid.Empty, pending.GetProperty("attemptId").GetGuid());
        var record = await McpCall(client, "get_document", key);
        Assert.Equal("inProgress", String(record, "state"));
        Assert.True(record.GetProperty("capabilities").GetProperty("pending").GetBoolean());
        var history = await McpCall(client, "get_document_history", new { workspaceId, documentId, limit = 1 });
        var latest = Assert.Single(history.GetProperty("revisions").EnumerateArray());
        Assert.Equal("maya", String(latest, "actorSubject"));
        Assert.Equal("start", String(latest, "transactionId"));
        var earlier = await McpCall(client, "get_document_history",
            new { workspaceId, documentId, before = history.GetProperty("nextBefore").GetInt64() });
        Assert.Equal(new long[] { 2, 1 }, earlier.GetProperty("revisions").EnumerateArray().Select(Revision));
    }

    [Fact]
    public async Task McpPreviewsTheLiveImpactAndOnlyStagesPermissionPreservingProposals()
    {
        await using var host = fixture.OpenHost(false);
        host.UseKestrel(0);
        var workspaceId = await Activate(host, Example("issue-tracker"));
        using var admin = host.As("owner", "issue-admins", "issue-editors");
        var issue = await CreateIssue(admin, workspaceId, "No resolution yet");
        await using var client = await ConnectMcp(admin, proposals: true);
        var active = await McpCall(client, "get_definition", new { workspaceId });
        var baseVersion = active.GetProperty("version").GetInt32();
        var definition = JsonNode.Parse(active.GetProperty("definition").GetRawText())!;
        var change = new { workspaceId, baseVersion, definition };
        var invalid = definition.DeepClone();
        invalid["documentTypes"]!["issue"]!["workflow"]!["transitions"]!["close"]!["to"] = "missing";
        var error = await McpCall(client, "preview_definition_change", change with { definition = invalid },
            "invalid_definition");
        Assert.Contains("unknown_reference", error.GetRawText());
        var elevated = definition.DeepClone();
        elevated["roles"]!["reviewer"]!["workspaceActions"]!.AsArray().Add("assignRoles");
        foreach (var tool in new[] { "preview_definition_change", "propose_definition_change" })
        {
            await McpCall(client, tool, change with { definition = elevated }, "forbidden");
            await McpCall(client, tool, change with { baseVersion = baseVersion + 1 }, "definition_changed");
        }

        var fields = definition["documentTypes"]!["issue"]!["fields"]!.AsObject();
        fields["resolution"]!["required"] = true;
        var blocked = await McpCall(client, "preview_definition_change", change);
        Assert.False(blocked.GetProperty("ready").GetBoolean());
        Assert.Contains(Diagnostics(blocked), d => d.GetProperty("documentId").GetGuid() == issue &&
                                                   String(d, "code") == "required_field");
        using var manager = host.As("configuration-only", "issue-admins");
        await using var limited = await ConnectMcp(manager);
        var restricted = await McpCall(limited, "preview_definition_change", change);
        Assert.False(restricted.GetProperty("ready").GetBoolean());
        Assert.Empty(Diagnostics(restricted));
        Assert.Equal(0, restricted.GetProperty("diagnosticCount").GetInt32());
        Assert.DoesNotContain(issue.ToString(), restricted.GetRawText());

        fields["resolution"]!.AsObject().Remove("required");
        fields["priority"] = JsonNode.Parse("""{"type":"quantity","label":"Priority"}""");
        Assert.True((await McpCall(client, "preview_definition_change", change)).GetProperty("ready").GetBoolean());
        var path = ProposalCollection(workspaceId);
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>(path)).EnumerateArray());
        var proposal = await McpCall(client, "propose_definition_change", change);
        var staged = Assert.Single((await admin.GetFromJsonAsync<JsonElement>(path)).EnumerateArray());
        Assert.Equal(proposal.GetProperty("proposalId").GetGuid(), staged.GetProperty("proposalId").GetGuid());
        Assert.True(JsonElement.DeepEquals(active, await McpCall(client, "get_definition", new { workspaceId })));
    }

    [Fact]
    public async Task McpRechecksWorkspaceRecordFieldAndHistoryAccessDuringTheSameSession()
    {
        await using var host = fixture.OpenHost(false);
        host.UseKestrel(0);
        var model = Example("issue-tracker");
        model["roles"]!["assignee"]!["documents"]!["issue"]!["actions"] = new JsonArray("readHistory");
        var workspaceId = await Activate(host, model);
        var inventory = await Activate(host, Example("inventory"));
        using var admin = host.As("maya", "issue-admins", "issue-editors");
        using var assignee = host.As("mcp-reader", "issue-assignees");
        var project = await CreateDocument(admin, workspaceId, "project", new { name = "Private project" });
        var documentId = await CreateDocument(admin, workspaceId, "issue", new
        {
            title = "Assigned", project, assignee = "mcp-reader", resolution = "Confidential outcome"
        });
        var hidden = await CreateIssue(admin, workspaceId, "Unassigned");
        var key = new { workspaceId, documentId };
        await using var editor = await ConnectMcp(admin);
        await using var reader = await ConnectMcp(assignee, writes: true, proposals: true);
        var full = await McpCall(editor, "get_document", key);
        Assert.Equal("Confidential outcome", String(full.GetProperty("fields"), "resolution"));
        var reduced = await McpCall(reader, "get_document", key);
        Assert.Equal("Assigned", String(reduced.GetProperty("fields"), "title"));
        Assert.Empty(reduced.GetProperty("capabilities").GetProperty("transitions").EnumerateObject());
        var page = await McpCall(reader, "query_documents", new { workspaceId, typeId = "issue" });
        Assert.Equal(documentId, OnlyMcpRow(page).GetProperty("documentId").GetGuid());
        var history = await McpCall(reader, "get_document_history", key);
        Assert.Single(history.GetProperty("revisions").EnumerateArray());
        var schema = await McpCall(reader, "describe_document_type", new { workspaceId, typeId = "issue" });
        foreach (var result in new[] { reduced, page, history, schema })
        {
            var text = result.GetRawText();
            Assert.DoesNotContain("resolution", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Confidential outcome", text);
            Assert.DoesNotContain(project.ToString(), text);
            Assert.DoesNotContain("Private project", text);
            Assert.DoesNotContain(hidden.ToString(), text);
        }

        await McpCall(reader, "describe_workspace", new { workspaceId = inventory }, "forbidden");
        await McpCall(reader, "get_document", new { workspaceId, documentId = hidden }, "forbidden");
        await McpCall(reader, "get_incoming", new { workspaceId, documentId = project }, "forbidden");
        await McpCall(reader, "get_definition", new { workspaceId }, "forbidden");
        await McpCall(reader, "query_documents", new
        {
            workspaceId, typeId = "issue", sort = new { field = "resolution", direction = "asc" }
        }, "invalid_query");
        var rejected = await McpCall(reader, "query_documents", new
        {
            workspaceId, typeId = "issue", filter = new
            {
                match = "all", conditions = new[] { new { field = "resolution", @operator = "equals", value = "Secret" } }
            }
        }, "invalid_query");
        Assert.DoesNotContain("Secret", rejected.GetRawText());
        await McpCall(reader, "update_document", new
        {
            workspaceId, documentId, expectedRevision = 1, fields = new { resolution = "Write" }, requestId = Guid.NewGuid()
        }, "forbidden");
        await McpCall(reader, "execute_transition", new
        {
            workspaceId, documentId, expectedRevision = 1, transition = "start", requestId = Guid.NewGuid()
        }, "forbidden");
        await McpCall(reader, "propose_definition_change", new { workspaceId, baseVersion = 1, definition = model }, "forbidden");
        Assert.True(JsonElement.DeepEquals(full, await McpCall(editor, "get_document", key)));

        var path = $"/api/workspaces/{workspaceId}/role-assignments";
        var role = Binding("mcp-reader", "editor");
        await GrantRole(admin, path, role);
        Assert.True(JsonElement.DeepEquals(full, await McpCall(reader, "get_document", key)));
        using var revoked = await Send(admin, HttpMethod.Delete, path, role);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        Assert.True(JsonElement.DeepEquals(reduced, await McpCall(reader, "get_document", key)));
        Assert.True(JsonElement.DeepEquals(history, await McpCall(reader, "get_document_history", key)));
    }

    private static Task<McpClient> ConnectMcp(HttpClient caller, bool writes = false, bool proposals = false) =>
        McpTestClient.StartAsync(caller.BaseAddress!, caller.DefaultRequestHeaders.Authorization!.Parameter!, writes, proposals);

    private static async Task<CallToolResult> InvokeMcp(McpClient client, string tool, object args)
    {
        var parameters = JsonSerializer.SerializeToElement(args).EnumerateObject()
            .ToDictionary(p => p.Name, p => (object?)p.Value);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return await client.CallToolAsync(tool, parameters, cancellationToken: timeout.Token);
    }

    private static async Task<JsonElement> McpCall(McpClient client, string tool, object args, string? error = null)
    {
        var result = await InvokeMcp(client, tool, args);
        Assert.NotNull(result.StructuredContent);
        var data = result.StructuredContent.Value;
        var advertised = Assert.Single(await client.ListToolsAsync(), t => t.Name == tool).ProtocolTool;
        var schema = JsonSchema.FromText(advertised.OutputSchema!.Value.GetRawText());
        var validation = schema.Evaluate(data, new EvaluationOptions { OutputFormat = OutputFormat.List });
        Assert.True(validation.IsValid, $"{tool} response failed validation: {JsonSerializer.Serialize(validation)}");
        Assert.True((result.IsError == true) == (error is not null), $"{tool} returned {data}");
        if (error is not null) Assert.Equal(error, String(data, "code"));
        return data;
    }

    private static JsonElement OnlyMcpRow(JsonElement page, int total = 1)
    {
        Assert.Equal(total, page.GetProperty("total").GetInt32());
        return Assert.Single(page.GetProperty("items").EnumerateArray());
    }
}
