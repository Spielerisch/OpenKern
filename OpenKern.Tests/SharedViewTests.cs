using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task DocumentTableQueriesUseReadableColumnsAndFilterBeforePagingWithoutAPublishedView()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition.AsObject().Remove("views");
        definition["appearance"]?.AsObject().Remove("navigation");
        foreach (var language in definition["translations"]?.AsObject() ?? [])
            language.Value?.AsObject().Remove("views");
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors");
        using var reader = host.As("lukas", "issue-assignees");
        await CreateDocument(editor, workspace, "issue", new { title = "Alpha", assignee = "lukas", resolution = "secret" });
        await CreateDocument(editor, workspace, "issue", new { title = "Zulu", assignee = "lukas" });
        await CreateDocument(editor, workspace, "issue", new { title = "Invisible", assignee = "maya" });
        var path = $"/api/workspaces/{workspace}/views/query";

        async Task<JsonElement> Run(HttpClient client, object query, string paging = "")
        {
            using var response = await client.PostAsJsonAsync(path + paging, query);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        var all = await Run(reader, new { typeId = "issue" });
        Assert.Equal(2, all.GetProperty("total").GetInt32());
        Assert.Contains("title", all.GetProperty("presentation").GetProperty("columns").EnumerateArray()
            .Select(f => f.GetProperty("fieldId").GetString()));
        Assert.DoesNotContain("resolution", all.GetRawText());
        var board = await Run(reader, new { typeId = "issue", columns = Array.Empty<string>(),
            card = new { title = "title", assignee = "resolution", group = "assignee" },
            sort = new { field = "title", direction = "asc" } }, "?limit=1");
        var slot = Assert.Single(board.GetProperty("presentation").GetProperty("card").EnumerateObject());
        Assert.Equal("title", slot.Name);
        var row = Assert.Single(board.GetProperty("items").EnumerateArray());
        Assert.Empty(row.GetProperty("fields").EnumerateObject());
        Assert.Equal("Alpha", row.GetProperty("cardFields").GetProperty("title").GetString());
        Assert.DoesNotContain("resolution", board.GetRawText());
        var page = await Run(reader, new { typeId = "issue", columns = new[] { "title" },
                sort = new { field = "title", direction = "asc" }, filter = new { match = "all",
                    conditions = new[] { new { field = "assignee", @operator = "equals", actor = "subject" } } } },
            "?offset=1&limit=1");
        Assert.Equal(2, page.GetProperty("total").GetInt32());
        Assert.Equal("Zulu", Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("fields")
            .GetProperty("title").GetString());
        using var denied = await reader.PostAsJsonAsync(path, new { typeId = "issue",
            filter = new { match = "any", conditions = new[] { new { field = "resolution", @operator = "equals", value = "secret" } } } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, denied.StatusCode);
        using var invalid = await reader.PostAsJsonAsync(path, new { typeId = "issue",
            filter = new { match = "all", conditions = new[] { new { field = "title", @operator = "unknown", value = "A" } } } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
    }

    [Fact]
    public async Task SharedOpenIssuesSurvivesActivationAndRestartAndPagesUnderCurrentPermissions()
    {
        Guid workspace, second, third;
        var definition = Example("issue-tracker");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        definition["documentTypes"]!["issue"]!["workflow"]!["transitions"]!["finish"] =
            JsonNode.Parse("""{"label":"Finish","from":"todo","to":"done"}""");
        definition["roles"]!["editor"]!["documents"]!["issue"]!["transitions"]!.AsArray().Add("finish");
        definition["views"]!["openIssues"]!["columns"]!.AsArray().Add("resolution");
        await using (var host = fixture.OpenHost(false))
        {
            var legacy = definition.DeepClone().AsObject();
            legacy.Remove("views");
            workspace = await Activate(host, legacy);
            using var editor = host.As("lukas", "issue-admins", "issue-editors");
            using var colleague = host.As("colleague", "issue-reviewers");
            var url = ViewUrl(workspace, "openIssues");
            var bad = definition.DeepClone();
            bad["views"]!["openIssues"]!["sort"]!["field"] = "missing";
            await Error(await Send(editor, HttpMethod.Post, ProposalCollection(workspace), bad),
                HttpStatusCode.UnprocessableEntity);
            var proposal = ProposalPath(workspace, await StageMigration(editor, workspace, definition));
            var preview = await editor.GetFromJsonAsync<JsonElement>(proposal);
            Assert.True(preview.GetProperty("ready").GetBoolean());
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(definition["views"]),
                preview.GetProperty("definition").GetProperty("views")));
            await Error(await editor.GetAsync(url), HttpStatusCode.NotFound, "view_not_found");
            await Write(editor, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);

            third = await CreateIssue(editor, workspace, "Zulu");
            second = await CreateDocument(editor, workspace, "issue",
                new { title = "Bravo", resolution = "Internal details" });
            var first = await CreateIssue(editor, workspace, "Alpha");
            var closed = await CreateIssue(editor, workspace, "Already done");
            await Transition(editor, DocumentUrl(workspace, closed), "finish", 1);
            await AssertViewPage(editor, url + "&limit=2", 3, first, second);
            await AssertViewPage(editor, url + "&offset=2&limit=2", 3, third);
            await Error(await colleague.GetAsync(url), HttpStatusCode.Forbidden);
            await GrantIncomingRead(editor, workspace, second, "colleague");
            var only = Assert.Single(await AssertViewPage(colleague, url, 1, second));
            Assert.Equal("Bravo", String(only.GetProperty("fields"), "title"));
            Assert.False(only.GetProperty("fields").TryGetProperty("resolution", out _));
            var editorRows = await AssertViewPage(editor, url, 3, first, second, third);
            Assert.Equal("Internal details", String(editorRows[1].GetProperty("fields"), "resolution"));
            await AssertViewPage(colleague, url + "&offset=1", 1);

            await Write(editor, HttpMethod.Post, DocumentUrl(workspace, second) + "/archive", new { },
                HttpStatusCode.OK);
            await AssertViewPage(editor, url, 2, first, third);
            await AssertViewPage(colleague, url, 0);
            Assert.True(Assert.Single(await AssertViewPage(colleague, url + "&scope=archived", 1, second))
                .GetProperty("archived").GetBoolean());
            await AssertViewPage(colleague, url + "&scope=both", 1, second);
            await AssertViewPage(editor, url + "&scope=both", 3, first, second, third);
            await Error(await editor.GetAsync(url + "&scope=unknown"), HttpStatusCode.BadRequest, "invalid_scope");
            await Error(await editor.GetAsync(url + "&limit=0"), HttpStatusCode.BadRequest, "invalid_page");
        }

        await using var restarted = fixture.OpenHost(false);
        using var manager = restarted.As("lukas", "issue-editors", "issue-admins");
        using var reader = restarted.As("colleague", "issue-reviewers");
        var active = await manager.GetFromJsonAsync<JsonElement>(DefinitionUrl(workspace));
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(definition["views"]),
            active.GetProperty("definition").GetProperty("views")));
        var archivedView = ViewUrl(workspace, "openIssues") + "&scope=archived";
        await AssertViewPage(reader, archivedView, 1, second);
        await GrantIncomingRead(manager, workspace, third, "colleague");
        using var revoked = await Send(manager, HttpMethod.Delete, DocumentUrl(workspace, second) + "/read-grants",
            new { issuer = WorkspaceApiHost.Issuer, subject = "colleague" });
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        await AssertViewPage(reader, archivedView, 0);
        await AssertViewPage(reader, ViewUrl(workspace, "openIssues") + "&scope=both", 1, third);
    }

    [Fact]
    public async Task PublishedInLastFiltersPagesBoardAndCsvUnderCurrentPermissions()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["documentTypes"]!["issue"]!["fields"]!["due"] =
            JsonNode.Parse("""{"type":"date","label":"Due"}""");
        definition["views"]!["openIssues"]!["filter"]!["conditions"]!.AsArray().Add(
            JsonNode.Parse("""{"field":"due","operator":"inLast","value":[7,"Days"]}"""));
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors", "issue-exporters");
        using var reader = host.As("mia", "issue-assignees", "issue-exporters");
        var current = await CreateDocument(editor, workspace, "project", new { name = "Current" });
        var future = await CreateDocument(editor, workspace, "project", new { name = "Future" });

        // Keep the relative fixtures away from both boundaries in case a request crosses UTC midnight.
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Task<Guid> Issue(string title, int days, Guid project, string assignee = "mia") =>
            CreateDocument(editor, workspace, "issue", new { title, due = today.AddDays(days), project, assignee });

        var first = await Issue("Alpha", -5, current);
        await Issue("Bravo", 2, future);
        var hidden = await Issue("Charlie", -3, current, "other");
        await Issue("Delta", -10, current);
        var last = await Issue("Echo", -1, current);
        await Transition(editor, DocumentUrl(workspace, last), "start", 1);

        await Check(editor, 1, first, hidden, last);
        await Check(reader, 0, first, last);

        async Task Check(HttpClient caller, long readableProjects, params Guid[] expected)
        {
            var url = ViewUrl(workspace, "openIssues");
            for (var offset = 0; offset <= expected.Length; offset++)
            {
                var page = await caller.GetFromJsonAsync<ViewPage>($"{url}&offset={offset}&limit=1");
                Assert.Equal(expected.Length, page!.Total);
                Assert.Equal(expected.Skip(offset).Take(1), page.Items.Select(row => row.DocumentId));
                var board = page.Presentation!;
                Assert.Equal(readableProjects, board.GroupCount);
                Assert.Equal(expected.Length, board.Lanes.Sum(lane => lane.Count));
                Assert.Equal(1, board.Lanes.Single(lane => lane.StateId == "inProgress").Count);
                Assert.Equal(expected.Length - 1, board.Lanes.Single(lane => lane.StateId == "todo").Count);
            }

            var csv = await caller.GetStringAsync($"/api/workspaces/{workspace}/views/export.csv?viewId=openIssues");
            var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(expected.Length + 1, lines.Length);
            for (var i = 0; i < expected.Length; i++)
                Assert.StartsWith($"\"{expected[i]}\",", lines[i + 1]);
        }
    }

    [Fact]
    public async Task AViewCanFilterAndSortByAnExplicitlyVisibleRestrictedTargetId()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var workspace = await Activate(host, definition);
        using var editor = host.As("owner", "issue-editors", "issue-admins");
        using var reader = host.As("reader", "issue-restorers");
        var project = await CreateDocument(editor, workspace, "project", new { name = "Private project name" });
        var linked = await CreateDocument(editor, workspace, "issue", new { title = "Linked", project });
        await CreateIssue(editor, workspace, "Unlinked");
        var field = definition["documentTypes"]!["issue"]!["fields"]!["project"]!;
        field["showRestrictedIds"] = true;
        definition["views"]!["byProject"] = JsonNode.Parse("""
                                                           {"label":"Project issues","typeId":"issue","columns":["project"],
                                                            "sort":{"field":"project","direction":"asc"},
                                                            "filter":{"match":"all","conditions":[{"field":"project","operator":"equals","value":"placeholder"}]}}
                                                           """);
        definition["views"]!["byProject"]!["filter"]!["conditions"]![0]!["value"] = project.ToString();

        async Task Apply(HttpClient client)
        {
            await Write(client, HttpMethod.Post,
                ProposalPath(workspace, await StageMigration(client, workspace, definition)) + "/apply", new { },
                HttpStatusCode.OK);
        }

        await Apply(editor);
        var url = ViewUrl(workspace, "byProject");
        var doc = await reader.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, linked));
        Assert.Equal(project, doc.GetProperty("fields").GetProperty("project").GetGuid());
        var row = Assert.Single(await AssertViewPage(reader, url, 1, linked));
        Assert.Equal(project, row.GetProperty("fields").GetProperty("project").GetGuid());
        Assert.Equal(project,
            Assert.Single(row.GetProperty("restrictedReferences").GetProperty("project").EnumerateArray()).GetGuid());
        Assert.DoesNotContain("Private project name", row.GetRawText());
        await Error(await reader.GetAsync(DocumentUrl(workspace, project)), HttpStatusCode.Forbidden);
        field["showRestrictedIds"] = false;
        await Apply(editor);
        await Error(await reader.GetAsync(url), HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task SharedViewsCheckEveryFilterAndSortInputBeforeMatchingOrCounting()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        var views = definition["views"]!;
        views["byResolution"] = views["openIssues"]!.DeepClone();
        views["byResolution"]!["sort"]!["field"] = "resolution";
        views["linked"] = JsonNode.Parse("""
                                         { "label":"Linked", "typeId":"issue", "columns":["title","project"],
                                           "filter":{"match":"any","conditions":[
                                             {"field":"title","operator":"lengthGreaterThan","value":3},
                                             {"field":"project","operator":"equals","value":"00000000-0000-0000-0000-000000000000"}]},
                                           "sort":{"field":"title","direction":"asc"} }
                                         """);
        views["onlySortLink"] = views["openIssues"]!.DeepClone();
        views["onlySortLink"]!["sort"]!["field"] = "project";
        views["hiddenInput"] = views["linked"]!.DeepClone();
        views["hiddenInput"]!["filter"]!["conditions"]![1] =
            JsonNode.Parse("""{"field":"resolution","operator":"equals","value":"private"}""");
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-admins", "issue-editors");
        using var reader = host.As("reader", "issue-restorers");
        var visible = await CreateDocument(editor, workspace, "project", new { name = "West" });
        var hidden = await CreateDocument(editor, workspace, "project", new { name = "East" });
        var a = await CreateDocument(editor, workspace, "issue", new { title = "Motor", project = visible });
        var b = await CreateDocument(editor, workspace, "issue", new { title = "Bearing", project = hidden });
        var c = await CreateDocument(editor, workspace, "issue", new { title = "Pin", project = visible });
        var empty = await CreateIssue(editor, workspace, "Spare");
        await Error(await reader.GetAsync(ViewUrl(workspace, "byResolution")), HttpStatusCode.Forbidden, "forbidden");
        await Error(await reader.GetAsync(ViewUrl(workspace, "hiddenInput")), HttpStatusCode.Forbidden, "forbidden");
        await Error(await reader.GetAsync(ViewUrl(workspace, "linked")), HttpStatusCode.Forbidden, "forbidden");
        await GrantIncomingRead(editor, workspace, visible, "reader");
        await AssertViewPage(reader, ViewUrl(workspace, "linked"), 1, a);
        var tied = new[] { a, c }.Order().ToArray();
        await AssertViewPage(reader, ViewUrl(workspace, "onlySortLink") + "&limit=1", 2, tied[0]);
        await AssertViewPage(reader, ViewUrl(workspace, "onlySortLink") + "&offset=1", 2, tied[1]);
        await AssertViewPage(editor, ViewUrl(workspace, "linked"), 3, b, a, empty);
    }

    [Fact]
    public async Task SharedViewComparesTypedLiteralsAndOmitsUnreadableDeletedLinks()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var fields = definition["documentTypes"]!["issue"]!["fields"]!;
        fields["flag/✓"] = JsonNode.Parse("""{"type":"boolean","label":"Flagged"}""");
        const string id = "pending / review";
        definition["views"]![id] = JsonNode.Parse("""
                                                  { "label":"Pending review", "typeId":"issue", "columns":["project","flag/✓"],
                                                    "filter":{"match":"all","conditions":[
                                                      {"field":"flag/✓","operator":"equals","value":true},
                                                      {"field":"title","operator":"notEquals","value":"Ignore"},
                                                      {"field":"title","operator":"lengthGreaterThan","value":1}]},
                                                    "sort":{"field":"project","direction":"desc"} }
                                                  """);
        definition["views"]!["cards"] = definition["views"]!["openIssues"]!.DeepClone();
        // A second view can show a link as a column without using it to filter or sort.
        definition["views"]!["openIssues"]!["columns"]!.AsArray().Add("project");
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors", "issue-deleters");
        using var reader = host.As("reader", "issue-restorers");
        var project = await CreateDocument(editor, workspace, "project", new { name = "Retired project" });

        Task<Guid> Issue(string title, bool flagged, Guid? link = null)
        {
            return CreateDocument(editor, workspace, "issue",
                new Dictionary<string, object?> { ["title"] = title, ["project"] = link, ["flag/✓"] = flagged });
        }

        var linked = await Issue("Review", true, project);
        var unlinked = await Issue("Unassigned", true);
        await Issue("Ignore", true);
        await Issue("Passed", false);
        await Issue("🎈", true);
        var noFlag = await CreateIssue(editor, workspace, "No flag");
        await AssertViewPage(editor, ViewUrl(workspace, id), 2, linked, unlinked);
        var path = DocumentUrl(workspace, project);
        await Write(editor, HttpMethod.Post, path + "/archive", new { }, HttpStatusCode.OK);
        await Write(editor, HttpMethod.Post, path + "/delete", new { }, HttpStatusCode.OK);
        var page = await AssertViewPage(editor, ViewUrl(workspace, id), 2, linked, unlinked);
        Assert.Equal(project, page[0].GetProperty("fields").GetProperty("project").GetGuid());
        Assert.Equal("project", Assert.Single(page[0].GetProperty("deletedReferences").EnumerateArray()).GetString());
        var cards = await editor.GetFromJsonAsync<JsonElement>(ViewUrl(workspace, "cards"));
        var deletedCard = cards.GetProperty("items").EnumerateArray()
            .Single(row => row.GetProperty("documentId").GetGuid() == linked);
        Assert.Equal("project",
            Assert.Single(deletedCard.GetProperty("deletedReferences").EnumerateArray()).GetString());
        Assert.Equal(0, cards.GetProperty("presentation").GetProperty("groupCount").GetInt64());
        var unrestricted = await reader.GetFromJsonAsync<JsonElement>(ViewUrl(workspace, "openIssues"));
        var rows = unrestricted.GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(rows, row => row.GetProperty("documentId").GetGuid() == noFlag);
        var hidden = Assert.Single(rows, row => row.GetProperty("documentId").GetGuid() == linked);
        Assert.False(hidden.GetProperty("fields").TryGetProperty("project", out _));
        Assert.False(hidden.TryGetProperty("deletedReferences", out _));
    }

    [Fact]
    public async Task SharedInventoryViewSortsQuantitiesNumericallyInItsOwnWorkspace()
    {
        await using var host = fixture.OpenHost(false);
        var inventory = await Activate(host, Example("inventory"));
        var issues = await Activate(host, Example("issue-tracker"));
        using var editor = host.As("editor", "inventory-counters", "inventory-services", "issue-editors");
        var warehouse = await CreateDocument(editor, inventory, "warehouse", new { name = "West" });
        var pencil = await CreateDocument(editor, inventory, "product", new { name = "Pencil" });
        var paper = await CreateDocument(editor, inventory, "product", new { name = "Paper" });
        var small = await CreateDocument(editor, inventory, "stock", new { warehouse, product = pencil, quantity = 2 });
        var large = await CreateDocument(editor, inventory, "stock",
            new { warehouse, product = paper, quantity = 15.5 });
        var stock = await AssertViewPage(editor, ViewUrl(inventory, "stockOnHand"), 2, large, small);
        Assert.Equal(15.5m, stock[0].GetProperty("fields").GetProperty("quantity").GetDecimal());
        var page = await editor.GetFromJsonAsync<JsonElement>(ViewUrl(inventory, "stockOnHand") + "&limit=1");
        var presentation = page.GetProperty("presentation");
        Assert.Empty(presentation.GetProperty("lanes").EnumerateArray());
        Assert.Equal(1, presentation.GetProperty("groupCount").GetInt64());
        Assert.Equal("West", String(presentation.GetProperty("referenceLabels"), warehouse.ToString()));
        Assert.Equal("Paper", String(presentation.GetProperty("referenceLabels"), paper.ToString()));
        Assert.False(presentation.GetProperty("referenceLabels").TryGetProperty(pencil.ToString(), out _));
        var ascending = ViewUrl(inventory, "stockOnHand") + "&sortDirection=asc&limit=1";
        await AssertViewPage(editor, ascending, 2, small);
        await AssertViewPage(editor, ascending + "&offset=1", 2, large);
        var first = (await editor.GetFromJsonAsync<JsonElement>(ascending)).GetProperty("presentation");
        Assert.Equal("asc", String(first.GetProperty("sort"), "direction"));
        Assert.Equal("Pencil", String(first.GetProperty("referenceLabels"), pencil.ToString()));
        Assert.False(first.GetProperty("referenceLabels").TryGetProperty(paper.ToString(), out _));
        await AssertViewPage(editor, ViewUrl(inventory, "stockOnHand") + "&limit=1", 2, large);
        await Error(await editor.GetAsync(ViewUrl(inventory, "stockOnHand") + "&sortDirection=other"),
            HttpStatusCode.BadRequest, "invalid_sort");
        using var outsider = host.As("assignee", "issue-assignees");
        await Error(await outsider.GetAsync(ascending), HttpStatusCode.Forbidden, "forbidden");
        await Error(await editor.GetAsync(ViewUrl(issues, "stockOnHand")), HttpStatusCode.NotFound, "view_not_found");
        await AssertViewPage(editor, ViewUrl(issues, "openIssues"), 0);
    }

    private static string ViewUrl(Guid workspace, string view)
    {
        return $"/api/workspaces/{workspace}/views/run?viewId={Uri.EscapeDataString(view)}";
    }

    private static async Task<JsonElement[]> AssertViewPage(HttpClient client, string url, int total, params Guid[] ids)
    {
        using var response = await client.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{url} returned {response.StatusCode}: {text}");
        var page = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.Equal(total, page.GetProperty("total").GetInt64());
        var rows = page.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(ids, rows.Select(r => r.GetProperty("documentId").GetGuid()));
        return rows;
    }
}
