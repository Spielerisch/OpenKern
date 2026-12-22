using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OpenKern.Components.QueriesAndExport.Exports.Business;
using OpenKern.Client.Components.QueriesAndExport.Search.DataAccess;
using OpenKern.Components.QueriesAndExport.Search.Contracts;
using OpenKern.Components.QueriesAndExport.Exports.Contracts;
using OpenKern.Client.Components.QueriesAndExport.Exports.DataAccess;
using OpenKern.Client.Components.QueriesAndExport.Views.DataAccess;
using OpenKern.Client.Components.DocumentsAndRelationships.Documents.DataAccess;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task CollectionSearchKeepsViewPermissionsCountsOrderAndExportAcrossPages()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["documentTypes"]!["issue"]!["searchFields"] = new JsonArray("title", "resolution");
        var workspace = await Activate(host, definition);
        using var editor = host.As("owner", "issue-editors");
        using var reader = host.As("mia", "issue-assignees", "issue-exporters");
        reader.BaseAddress = new Uri(reader.BaseAddress!, "api/");
        using var restricted = host.As("mia", "issue-assignees");
        restricted.BaseAddress = reader.BaseAddress;
        var views = new WorkspaceDirectory(reader);
        var docs = new DocumentWorkspaceClient(reader);
        const string text = "50%_A&b";
        const string viewId = "myOpenIssues";
        var first = await CreateDocument(editor, workspace, "issue", new { title = "Alpha " + text, assignee = "mia" });
        var last = await CreateDocument(editor, workspace, "issue", new { title = "Zulu 50%_a&B", assignee = "mia" });
        await CreateDocument(editor, workspace, "issue", new { title = "Secret", resolution = text, assignee = "mia" });
        await CreateDocument(editor, workspace, "issue", new { title = "Other " + text, assignee = "another" });
        await CreateDocument(editor, workspace, "issue", new { title = "50xxxZA&b", assignee = "mia" });
        var page = await views.ReadAsync(workspace, viewId, 1, 1, null, default, "desc", text);
        Assert.Equal(2, page.Total);
        Assert.Equal(first, Assert.Single(page.Items).DocumentId);
        Assert.Equal(2, page.Presentation!.Lanes.Sum(lane => lane.Count));
        Assert.True(page.Presentation.CanExport);
        var query = await views.QueryAsync(workspace, new("issue"), 0, 50, null, default, text);
        Assert.Equal(2, query.Total);
        Assert.False(query.Presentation!.CanExport);
        Assert.False((await new WorkspaceDirectory(restricted).ReadAsync(workspace, viewId, 0, 50, null, default,
            null, text)).Presentation!.CanExport);
        using var denied = await new CsvClient(restricted).DownloadAsync(workspace, viewId, null, text, default);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var csv = await new CsvClient(reader).DownloadAsync(workspace, viewId, "desc", text, default);
        var lines = (await csv.Content.ReadAsStringAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Contains(last.ToString(), lines[1]);
        Assert.Contains(first.ToString(), lines[2]);
        await Write(editor, HttpMethod.Post, DocumentUrl(workspace, first) + "/archive", new { }, HttpStatusCode.OK);
        var archive = await docs.ArchivePageAsync(workspace, null, 0, default, text);
        Assert.Equal(first, Assert.Single(archive.Items).DocumentId);
        Assert.Empty((await docs.ArchivePageAsync(workspace, "issue", 0, default, "Zulu")).Items);
        Assert.Equal(last, Assert.Single((await views.ReadAsync(workspace, viewId, 0, 50, null, default, null,
            "iSs-2")).Items).DocumentId);
    }

    [Fact]
    public async Task SearchReturnsOnlyReadableConfiguredMatchesAndLooksUpImmutableNumbers()
    {
        await using var host = fixture.OpenHost(false);
        var def = Example("issue-tracker");
        var issue = def["documentTypes"]!["issue"]!;
        issue["searchFields"] = new JsonArray("title", "resolution");
        issue["fields"]!["notes"] = JsonNode.Parse("""{"label":"Notes","type":"text"}""");
        var workspace = await Activate(host, def);
        using var editor = host.As("lukas", "issue-admins", "issue-editors");
        using var colleague = host.As("mia", "issue-assignees");
        const string phrase = "50%_ready";
        var visible =
            await CreateDocument(editor, workspace, "issue", new { title = phrase + " now", assignee = "mia" });
        await CreateDocument(editor, workspace, "issue", new { title = "Beta", resolution = phrase, assignee = "mia" });
        var notesOnly = await CreateDocument(editor, workspace, "issue",
            new { title = "Gamma", notes = phrase, assignee = "mia" });
        await CreateDocument(editor, workspace, "issue", new { title = phrase, assignee = "someone-else" });
        var uppercase = await CreateDocument(editor, workspace, "issue", new { title = phrase.ToUpperInvariant(), assignee = "mia" });
        await CreateDocument(editor, workspace, "issue", new { title = "50xyzXready", assignee = "mia" });
        Assert.Equal(phrase,
            String(
                (await colleague.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, notesOnly)))
                .GetProperty("fields"), "notes"));
        var search = $"/api/workspaces/{workspace}/search?text={Uri.EscapeDataString(phrase)}";
        var rows = await AssertViewPage(colleague, search, 2, new[] { visible, uppercase }.Order().ToArray());
        var match = rows.Single(r => r.GetProperty("documentId").GetGuid() == visible);
        var otherCase = rows.Single(r => r.GetProperty("documentId").GetGuid() == uppercase);
        Assert.Equal(phrase.ToUpperInvariant(), String(otherCase, "excerpt"));
        Assert.Equal("title", String(match, "field"));
        Assert.Equal(phrase + " now", String(match, "excerpt"));
        var number = String(match, "number");
        var lookup = DocumentsUrl(workspace) + "/by-number?number=" + Uri.EscapeDataString(number!);
        Assert.Equal(visible,
            (await colleague.GetFromJsonAsync<JsonElement>(lookup)).GetProperty("documentId").GetGuid());
        issue["numberPrefix"] = "BUG-";
        await Write(editor, HttpMethod.Post,
            ProposalPath(workspace, await StageMigration(editor, workspace, def)) + "/apply", new { },
            HttpStatusCode.OK);
        Assert.Equal(number, String(await colleague.GetFromJsonAsync<JsonElement>(lookup), "number"));
        await Write(editor, HttpMethod.Post, DocumentUrl(workspace, visible) + "/archive", new { }, HttpStatusCode.OK);
        await AssertViewPage(colleague, search, 1, uppercase);
        await AssertViewPage(colleague, search + "&scope=archived", 1, visible);
        await AssertViewPage(colleague, search + "&scope=both&typeId=issue", 2, new[] { visible, uppercase }.Order().ToArray());
        using var outsider = host.As("other", "issue-assignees");
        await Error(await outsider.GetAsync(lookup), HttpStatusCode.NotFound, "document_not_found");
    }

    [Fact]
    public async Task WorkspaceSearchCombinesNumbersAndReadableTextBeforeCountingAndPaging()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var issueType = definition["documentTypes"]!["issue"]!;
        issueType["displayField"] = "resolution";
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors");
        using var reader = host.As("mia", "issue-assignees");
        reader.BaseAddress = new Uri(reader.BaseAddress!, "api/");
        var client = new WorkspaceSearchClient(reader);
        var ct = CancellationToken.None;

        var first = await CreateDocument(editor, workspace, "issue", new { title = "ISS-1", assignee = "mia", resolution = "Private title" });
        var second = await CreateDocument(editor, workspace, "issue", new { title = "Check ISS-1 again", assignee = "mia" });
        var hidden = await CreateDocument(editor, workspace, "issue", new { title = "ISS-1", assignee = "another" });
        var combined = await client.FindAsync(workspace, "iSs-1", null, "active", 1, ct);
        Assert.Equal(2, combined.Total);
        Assert.Equal(new[] { first, second }, combined.Items.Select(item => item.DocumentId));
        Assert.Null(combined.Items[0].Field);
        Assert.Null(combined.Items[0].Label);
        Assert.Equal("title", combined.Items[1].Field);
        Assert.Equal("ISS-1 again", combined.Items[1].Excerpt);
        Assert.DoesNotContain(combined.Items, item => item.DocumentId == hidden);
        var prefix = await client.FindAsync(workspace, "isS-", null, "both", 1, ct);
        Assert.Equal(2, prefix.Total);
        Assert.All(prefix.Items, item => Assert.Null(item.Field));
        var keyOnly = await reader.GetFromJsonAsync<SearchPage>($"workspaces/{workspace}/search?text=iss-2");
        Assert.Equal(second, Assert.Single(keyOnly!.Items).DocumentId);
        var next = await reader.GetFromJsonAsync<SearchPage>($"workspaces/{workspace}/search?text=iss-1&limit=1&offset=1");
        Assert.Equal(2, next!.Total);
        Assert.Equal(second, Assert.Single(next.Items).DocumentId);
        Assert.Empty((await client.FindAsync(workspace, "ISS-3", null, "both", 1, ct)).Items);
        Assert.Empty((await client.FindAsync(workspace, "UNKNOWN-1", null, "both", 1, ct)).Items);
        Assert.Empty((await client.FindAsync(workspace, "ISS-1", "project", "both", 1, ct)).Items);
        var project = await CreateDocument(editor, workspace, "project", new { name = "Billing" });
        var projectMatch = await editor.GetFromJsonAsync<SearchPage>($"/api/workspaces/{workspace}/search?typeId=project&text=prj-1");
        Assert.Equal(project, Assert.Single(projectMatch!.Items).DocumentId);

        await Write(editor, HttpMethod.Post, DocumentUrl(workspace, first) + "/archive", new { }, HttpStatusCode.OK);
        Assert.Equal(first, Assert.Single((await client.FindAsync(workspace, "ISS-1", null, "archived", 1, ct)).Items).DocumentId);
        Assert.Equal(second, Assert.Single((await client.FindAsync(workspace, "ISS-1", null, "active", 1, ct)).Items).DocumentId);

        for (var n = 4; n < 10; n++)
            await CreateDocument(editor, workspace, "issue", new { title = $"Internal task {n}", assignee = "another" });
        var tenth = await CreateDocument(editor, workspace, "issue", new { title = "Review budget", assignee = "mia" });
        var relatedKeys = await client.FindAsync(workspace, "iss-1", null, "both", 1, ct);
        Assert.Equal(3, relatedKeys.Total);
        Assert.Equal(first, relatedKeys.Items[0].DocumentId);
        Assert.Contains(relatedKeys.Items, item => item.DocumentId == tenth && item.Number == "ISS-10" && item.Field is null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenCsvFinishesWithAuthorizedRowsWhenTheExportRightOrViewIsRemoved(bool removeView)
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var workspace = await Activate(host, definition);
        using var admin = host.As("operator", "issue-admins", "issue-editors");
        using var reader = host.As("analyst", "issue-editors");
        var assignments = $"/api/workspaces/{workspace}/role-assignments";
        var grant = Binding("analyst", "exporter");
        await GrantRole(admin, assignments, grant);
        await CreateIssue(admin, workspace, "A first");
        await CreateIssue(admin, workspace, "B withheld");

        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var streamHost = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddScoped<CsvExports>();
            services.AddScoped<ICsvExports>(provider =>
                new PausedExport(provider.GetRequiredService<CsvExports>(), paused, resume));
        }));
        using var stream = streamHost.CreateClient();
        stream.DefaultRequestHeaders.Authorization = reader.DefaultRequestHeaders.Authorization;
        var url = $"/api/workspaces/{workspace}/views/export.csv?viewId=openIssues";
        var pending = stream.GetStringAsync(url);
        try
        {
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (removeView)
            {
                definition["views"]!.AsObject().Remove("openIssues");
                var proposal = await StageMigration(admin, workspace, definition);
                await Write(admin, HttpMethod.Post, ProposalPath(workspace, proposal) + "/apply", new { },
                    HttpStatusCode.OK);
            }
            else
            {
                using var revoke = await Send(admin, HttpMethod.Delete, assignments, grant);
                Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
            }
        }
        finally
        {
            resume.TrySetResult();
        }

        var csv = await pending;
        Assert.Equal(2, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("A first", csv);
        Assert.DoesNotContain("B withheld", csv);
        await Error(await reader.GetAsync(url), removeView ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ArchivedCsvUsesCurrentStateRulesForExportedRowsAndColumnNames()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var type = definition["documentTypes"]!["issue"]!;
        type["actionStates"] = JsonNode.Parse("""{"export":["todo"]}""");
        definition["views"]!["openIssues"]!["columns"]!.AsArray().Add("resolution");
        var workspace = await Activate(host, definition);
        using var editor = host.As("author", "issue-editors", "issue-exporters", "issue-admins");
        var first = await CreateDocument(editor, workspace, "issue", new { title = "One", resolution = "Held" });
        var second = await CreateDocument(editor, workspace, "issue",
            new { title = "Two", resolution = "Eligible in progress" });
        await Transition(editor, DocumentUrl(workspace, second), "start", 1);
        await Write(editor, HttpMethod.Post, DocumentUrl(workspace, first) + "/archive", new { }, HttpStatusCode.OK);
        type["fields"]!["resolution"]!["readStates"] = new JsonArray("inProgress");
        var restriction = await StageMigration(editor, workspace, definition);
        await Write(editor, HttpMethod.Post, ProposalPath(workspace, restriction) + "/apply", new { },
            HttpStatusCode.OK);
        var url = $"/api/workspaces/{workspace}/views/export.csv?viewId=openIssues";
        var active = await editor.GetStringAsync(url);
        Assert.Single(active.Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
        var archived = await editor.GetStringAsync(url + "&scope=archived");
        Assert.Contains(first.ToString(), archived);
        Assert.DoesNotContain(second.ToString(), archived);
        Assert.DoesNotContain("resolution", archived);
        Assert.DoesNotContain("Held", archived);

        type["actionStates"]!["export"] = new JsonArray("todo", "inProgress");
        var proposal = await StageMigration(editor, workspace, definition);
        await Write(editor, HttpMethod.Post, ProposalPath(workspace, proposal) + "/apply", new { }, HttpStatusCode.OK);
        var both = await editor.GetStringAsync(url + "&scope=both");
        Assert.Contains("\"fields.resolution\"", both);
        Assert.Contains(first.ToString(), both);
        Assert.Contains(second.ToString(), both);
        Assert.Contains("Eligible in progress", both);
        Assert.DoesNotContain("Held", both);
        Assert.DoesNotContain("resolution", await editor.GetStringAsync(url + "&scope=archived"));
    }

    [Fact]
    public async Task CsvExportStreamsPastPageSizeAndRechecksGrantsBeforeTheNextRow()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        definition["views"]!["openIssues"]!["columns"]!.AsArray().Add("resolution");
        var workspace = await Activate(host, definition);
        using var editor = host.As("lukas", "issue-admins", "issue-editors", "issue-exporters");
        using var plain = host.As("other", "issue-editors");
        var url = $"/api/workspaces/{workspace}/views/export.csv?viewId=openIssues";
        await Error(await plain.GetAsync(url), HttpStatusCode.Forbidden);
        var first = await CreateDocument(editor, workspace, "issue",
            new { title = "000,\"quoted\"", resolution = "Internal" });
        var last = await CreateIssue(editor, workspace, "zzz withheld");
        for (var i = 1; i <= 50; i++) await CreateIssue(editor, workspace, i.ToString("D3"));
        using var all = await editor.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        Assert.Equal("text/csv", all.Content.Headers.ContentType?.MediaType);
        var csv = await all.Content.ReadAsStringAsync();
        Assert.Equal(53, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("\"000,\"\"quoted\"\"\"", csv);

        await GrantIncomingRead(editor, workspace, first, "reader");
        await GrantIncomingRead(editor, workspace, last, "reader");
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var streamHost = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddScoped<CsvExports>();
            services.AddScoped<ICsvExports>(provider =>
                new PausedExport(provider.GetRequiredService<CsvExports>(), paused, resume));
        }));
        using var reader = host.As("reader", "issue-exporters");
        using var stream = streamHost.CreateClient();
        stream.DefaultRequestHeaders.Authorization = reader.DefaultRequestHeaders.Authorization;
        var pending = stream.GetStringAsync(url);
        try
        {
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var revoke = await Send(editor, HttpMethod.Delete, DocumentUrl(workspace, last) + "/read-grants",
                new { issuer = WorkspaceApiHost.Issuer, subject = "reader" });
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        }
        finally
        {
            resume.TrySetResult();
        }

        var limited = await pending;
        Assert.Contains(first.ToString(), limited);
        Assert.DoesNotContain(last.ToString(), limited);
        Assert.DoesNotContain("withheld", limited);
        Assert.DoesNotContain("resolution", limited);
        Assert.DoesNotContain("Internal", limited);
    }

    private sealed class PausedExport(ICsvExports inner, TaskCompletionSource paused, TaskCompletionSource resume)
        : ICsvExports
    {
        public async IAsyncEnumerable<string> LinesAsync(Guid workspaceId, ExportViewRequest request,
            [EnumeratorCancellation] CancellationToken ct)
        {
            var lines = 0;
            await foreach (var line in inner.LinesAsync(workspaceId, request, ct))
            {
                yield return line;
                if (++lines == 2)
                {
                    paused.SetResult();
                    await resume.Task.WaitAsync(ct);
                }
            }
        }
    }
}