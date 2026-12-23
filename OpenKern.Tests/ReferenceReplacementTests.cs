using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    private static JsonNode IssueWithProjectSet()
    {
        var definition = Example("issue-tracker");
        var roles = definition["roles"]!;
        roles["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        // Same rights on issues, but the service has no type-wide grant on projects.
        roles["receiver"]!["documents"]!["issue"] = roles["editor"]!["documents"]!["issue"]!.DeepClone();
        definition["documentTypes"]!["issue"]!["fields"]!["projects"] = JsonNode.Parse(
            """{"label":"Projects","type":"reference","targetType":"project","multiple":true}""");
        return definition;
    }

    [Fact]
    public async Task RestrictedProjectSetCannotBeReplacedByRoundTripOrClear()
    {
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, IssueWithProjectSet());
        using var owner = host.As("owner", "issue-editors", "issue-admins");
        using var editor = host.As("limited", "issue-services");
        var a = await CreateDocument(owner, workspace, "project", new { name = "Visible" });
        var b = await CreateDocument(owner, workspace, "project", new { name = "Hidden" });
        var issue = await CreateDocument(owner, workspace, "issue", new { title = "Original", projects = new[] { a, b } });
        var url = DocumentUrl(workspace, issue);
        await GrantIncomingRead(owner, workspace, a, "limited");
        var before = await AssertProjects(owner, url, 1, a, b);
        Assert.True(CanReplaceProjects(before));
        var projected = (await editor.GetFromJsonAsync<DocumentView>(url))!;
        Assert.Contains("projects", projected.Capabilities!.EditableFields);
        Assert.False(CanReplaceProjects(projected));
        Assert.Equal(new[] { a }, ReadIds(projected.Fields, "projects"));
        var visible = projected.Fields.GetProperty("projects");
        foreach (var fields in new object[]
                 {
                     new { projects = visible }, new { projects = Array.Empty<Guid>() }, new { projects = (object?)null },
                     new { title = "Partial", projects = visible }
                 })
        {
            var problem = await Write(editor, HttpMethod.Patch, url, new { expectedRevision = projected.Revision, fields },
                HttpStatusCode.Forbidden, Guid.NewGuid());
            Assert.Equal("forbidden", String(problem, "code"));
            Assert.False(problem.TryGetProperty("diagnostics", out _));
            Assert.False(problem.TryGetProperty("errors", out _));
            Assert.DoesNotContain(b.ToString(), problem.GetRawText());
            Assert.DoesNotContain("Hidden", problem.GetRawText());
            var unchanged = await AssertProjects(owner, url, 1, a, b);
            Assert.Equal("Original", String(unchanged.Fields, "title"));
        }

        await AssertNoWriteEffects(workspace);
        await Write(editor, HttpMethod.Patch, url,
            new { expectedRevision = 1, fields = new { title = "Edited", project = a } }, HttpStatusCode.OK);
        var edited = await AssertProjects(owner, url, 2, a, b);
        Assert.Equal("Edited", String(edited.Fields, "title"));
        Assert.Equal(a, edited.Fields.GetProperty("project").GetGuid());
    }

    [Fact]
    public async Task ProjectSetReplacementDependsOnScopeEvenWhenEveryMemberIsVisible()
    {
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, IssueWithProjectSet());
        using var owner = host.As("owner", "issue-editors", "issue-admins");
        using var editor = host.As("limited", "issue-services");
        var a = await CreateDocument(owner, workspace, "project", new { name = "A" });
        var b = await CreateDocument(owner, workspace, "project", new { name = "B" });
        var url = DocumentUrl(workspace, await CreateIssue(editor, workspace, "Empty"));
        await Error(await editor.PatchAsJsonAsync(url, new { fields = new { projects = Array.Empty<Guid>() } }),
            HttpStatusCode.Forbidden, "forbidden");
        await AssertProjects(owner, url, 1);
        await GrantIncomingRead(owner, workspace, a, "limited");
        await Error(await editor.PostAsJsonAsync(DocumentsUrl(workspace),
            new { typeId = "issue", fields = new { title = "Unreadable", projects = new[] { b } } }),
            HttpStatusCode.Forbidden, "forbidden");
        var fields = new { title = "All visible", projects = new[] { a } };
        url = DocumentUrl(workspace, await CreateDocument(editor, workspace, "issue", fields));
        Assert.False(CanReplaceProjects(await AssertProjects(editor, url, 1, a)));
        await Error(await editor.PatchAsJsonAsync(url, new { expectedRevision = 1, fields }),
            HttpStatusCode.Forbidden, "forbidden");
        await AssertProjects(owner, url, 1, a);

        var revision = 1;
        foreach (var projects in new Guid[]?[] { [b], [], [a, b], null })
        {
            await Write(owner, HttpMethod.Patch, url, new { expectedRevision = revision, fields = new { projects } },
                HttpStatusCode.OK);
            await AssertProjects(owner, url, ++revision, projects ?? []);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProjectSetReplacementRequiresMoreThanConditionalOrStateLimitedReads(bool conditional)
    {
        await using var host = fixture.OpenHost(false);
        var definition = IssueWithProjectSet();
        var project = definition["documentTypes"]!["project"]!;
        if (conditional)
            definition["roles"]!["receiver"]!["documents"]!["project"] =
                JsonNode.Parse("""{"readWhen":[{"states":["open"]}]}""");
        else
            project["actionStates"] = JsonNode.Parse("""{"read":["open"]}""");
        var workspace = await Activate(host, definition);
        using var owner = host.As("owner", "issue-editors");
        using var editor = host.As("limited", conditional ? "issue-services" : "issue-editors");
        var target = await CreateDocument(owner, workspace, "project", new { name = "Open" });
        var fields = new { title = "Visible", projects = new[] { target } };
        var url = DocumentUrl(workspace, await CreateDocument(owner, workspace, "issue", fields));
        Assert.False(CanReplaceProjects(await AssertProjects(editor, url, 1, target)));
        await Error(await editor.PatchAsJsonAsync(url, new { fields }), HttpStatusCode.Forbidden, "forbidden");
        await AssertProjects(owner, url, 1, target);
    }

    [Fact]
    public async Task ProjectSetReplacementStillValidatesRequiredAndForeignTargets()
    {
        await using var host = fixture.OpenHost(false);
        var definition = IssueWithProjectSet();
        definition["documentTypes"]!["issue"]!["fields"]!["projects"]!["required"] = true;
        var workspace = await Activate(host, definition);
        using var owner = host.As("owner", "issue-editors");
        var local = await CreateDocument(owner, workspace, "project", new { name = "Local" });
        var foreign = await CreateDocument(owner, await Activate(host, definition), "project", new { name = "Foreign" });
        var id = await CreateDocument(owner, workspace, "issue", new { title = "Required", projects = new[] { local } });
        var url = DocumentUrl(workspace, id);
        await Error(await owner.PatchAsJsonAsync(url, new { fields = new { projects = Array.Empty<Guid>() } }),
            HttpStatusCode.UnprocessableEntity, "required_field");
        foreach (var target in new[] { id, foreign })
            await Error(await owner.PatchAsJsonAsync(url, new { fields = new { projects = new[] { target } } }),
                HttpStatusCode.UnprocessableEntity, "invalid_reference");
        await AssertProjects(owner, url, 1, local);
    }

    [Fact]
    public async Task ProjectSetTransitionInputsAreCheckedBeforeStaging()
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var workspace = await Activate(host, IssueWithProjectSet(), receiver);
        using var owner = host.As("owner", "issue-editors", "issue-admins");
        using var editor = host.As("limited", "issue-services");
        var a = await CreateDocument(owner, workspace, "project", new { name = "A" });
        var b = await CreateDocument(owner, workspace, "project", new { name = "B" });
        await GrantIncomingRead(owner, workspace, a, "limited");
        var issue = await CreateDocument(owner, workspace, "issue", new { title = "Review", projects = new[] { a, b } });
        var url = DocumentUrl(workspace, issue);
        var fields = new { projects = new[] { a }, resolution = "Done" };
        await Error(await Send(editor, HttpMethod.Post, url + "/transitions/start",
            new { expectedRevision = 1, fields }, Guid.NewGuid()), HttpStatusCode.Forbidden, "forbidden");
        Assert.Equal("todo", (await AssertProjects(owner, url, 1, a, b)).State);
        await Transition(editor, url, "start", 1);
        var close = new { expectedRevision = 2, fields };
        await Error(await Send(editor, HttpMethod.Post, url + "/transitions/close", close, Guid.NewGuid()),
            HttpStatusCode.Forbidden, "forbidden");
        var unchanged = await AssertProjects(owner, url, 2, a, b);
        Assert.Equal("inProgress", unchanged.State);
        Assert.False(unchanged.Fields.TryGetProperty("resolution", out _));
        await AssertNoWriteEffects(workspace);

        await Write(owner, HttpMethod.Post, url + "/transitions/close", close, HttpStatusCode.Accepted);
        (await receiver.NextCheck()).Response.SetResult(new WorkflowReceiver.Reply(200, true));
        Assert.Equal(3, Revision(await receiver.NextNotification()));
        Assert.Equal("done", (await AssertProjects(owner, url, 3, a)).State);
    }

    [Fact]
    public async Task ProjectSetTransitionRechecksTheSubmittersScopeButNotInheritedLinks()
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var definition = IssueWithProjectSet();
        definition["roles"]!["projectsReader"] = JsonNode.Parse("""{"documents":{"project":{"actions":["read"]}}}""");
        var workspace = await Activate(host, definition, receiver);
        using var owner = host.As("owner", "issue-editors", "issue-admins");
        using var editor = host.As("submitter", "issue-services");
        var roles = $"/api/workspaces/{workspace}/role-assignments";
        var grant = Binding("submitter", "projectsReader");
        await GrantRole(owner, roles, grant);
        var a = await CreateDocument(owner, workspace, "project", new { name = "A" });
        var b = await CreateDocument(owner, workspace, "project", new { name = "B" });
        await GrantIncomingRead(owner, workspace, a, "submitter");
        var issue = await CreateDocument(owner, workspace, "issue", new { title = "Review", projects = new[] { b } });
        var url = DocumentUrl(workspace, issue);
        await Write(editor, HttpMethod.Post, url + "/transitions/start",
            new { expectedRevision = 1, fields = new { projects = new[] { a, b } } }, HttpStatusCode.OK);
        Assert.True(CanReplaceProjects(await AssertProjects(editor, url, 2, a, b)));
        var close = url + "/transitions/close";
        var key = Guid.NewGuid();
        var request = new { expectedRevision = 2, fields = new { resolution = "Done", projects = new[] { a } } };
        var staged = await Write(editor, HttpMethod.Post, close, request, HttpStatusCode.Accepted, key);
        var check = await receiver.NextCheck();
        using var revoked = await Send(owner, HttpMethod.Delete, roles, grant);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        var limited = (await editor.GetFromJsonAsync<DocumentView>(url))!;
        Assert.False(CanReplaceProjects(limited));
        Assert.Equal(new[] { a }, ReadIds(limited.Fields, "projects"));
        check.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        var attempt = await WaitForAttempt(owner, url + "/attempts/" + staged.GetProperty("attemptId").GetGuid(),
            "cancelled");
        Assert.Equal("permission_revoked", String(attempt, "reason"));
        Assert.Equal(0, await NotificationCount(workspace, issue));
        var current = await AssertProjects(owner, url, 2, a, b);
        Assert.Equal("inProgress", current.State);
        Assert.False(current.Fields.TryGetProperty("resolution", out _));
        Assert.False(current.Capabilities!.Pending);

        // The committed staging receipt still replays. A new request must omit the set.
        Assert.True(JsonElement.DeepEquals(staged,
            await Write(editor, HttpMethod.Post, close, request, HttpStatusCode.Accepted, key)));
        await Error(await editor.PostAsJsonAsync(close, request), HttpStatusCode.Forbidden, "forbidden");
        await Write(editor, HttpMethod.Post, close, new { expectedRevision = 2, fields = new { resolution = "Done" } },
            HttpStatusCode.Accepted);
        (await receiver.NextCheck()).Response.SetResult(new WorkflowReceiver.Reply(200, true));
        Assert.Equal(3, Revision(await receiver.NextNotification()));
        Assert.Equal("done", (await AssertProjects(owner, url, 3, a, b)).State);
    }

    [Fact]
    public async Task ProjectSetRestoreCorrectionsMatchTheSelectedStateForm()
    {
        await using var host = fixture.OpenHost(false);
        var definition = IssueWithProjectSet();
        definition["documentTypes"]!["issue"]!["fields"]!["projects"]!["editStates"] = new JsonArray("todo");
        var workspace = await Activate(host, definition);
        using var owner = host.As("owner", "issue-editors", "issue-admins", "issue-restorers");
        using var editor = host.As("limited", "issue-services", "issue-restorers");
        var a = await CreateDocument(owner, workspace, "project", new { name = "A" });
        var b = await CreateDocument(owner, workspace, "project", new { name = "B" });
        await GrantIncomingRead(owner, workspace, a, "limited");
        var issue = await CreateDocument(owner, workspace, "issue", new { title = "Archive", projects = new[] { a, b } });
        var url = DocumentUrl(workspace, issue);
        await Transition(owner, url, "start", 1);
        await Write(owner, HttpMethod.Post, url + "/archive", new { expectedRevision = 2 }, HttpStatusCode.OK);
        var form = url + "/restore-form?state=todo";
        var restricted = await editor.GetFromJsonAsync<DocumentRestoreForm>(form);
        Assert.Contains(restricted!.CorrectionFields, f => f.FieldId == "title");
        Assert.DoesNotContain(restricted.CorrectionFields, f => f.FieldId == "projects");
        var permitted = await owner.GetFromJsonAsync<DocumentRestoreForm>(form);
        Assert.Contains(permitted!.CorrectionFields, f => f.FieldId == "projects" && f.CanReplaceSet);
        var fields = new { title = "Corrected", projects = new[] { a } };
        await Error(await Send(editor, HttpMethod.Post, url + "/restore",
                new { expectedRevision = 3, state = "todo", fields }, Guid.NewGuid()),
            HttpStatusCode.Forbidden, "forbidden");
        var archived = await AssertProjects(owner, url, 3, a, b);
        Assert.True(archived.Archived);
        Assert.Equal("Archive", String(archived.Fields, "title"));
        await AssertNoWriteEffects(workspace);
        await Write(editor, HttpMethod.Post, url + "/restore", new { expectedRevision = 3, state = "inProgress" },
            HttpStatusCode.OK);
        Assert.False((await AssertProjects(owner, url, 4, a, b)).Archived);
        await Write(owner, HttpMethod.Post, url + "/archive", new { expectedRevision = 4 }, HttpStatusCode.OK);
        await Write(owner, HttpMethod.Post, url + "/restore", new { expectedRevision = 5, state = "todo", fields },
            HttpStatusCode.OK);
        Assert.Equal("todo", (await AssertProjects(owner, url, 6, a)).State);
    }

    private static bool CanReplaceProjects(DocumentView view) =>
        Assert.Single(view.FieldSchema!, f => f.FieldId == "projects").CanReplaceSet;

    private static async Task<DocumentView> AssertProjects(HttpClient observer, string url, int revision,
        params Guid[] projects)
    {
        var doc = (await observer.GetFromJsonAsync<DocumentView>(url))!;
        Assert.Equal(revision, doc.Revision);
        Assert.Equal(revision, (await observer.GetFromJsonAsync<JsonElement>(url + "/history")).GetArrayLength());
        if (projects.Length == 0) Assert.False(doc.Fields.TryGetProperty("projects", out _));
        else Assert.Equal(projects.Order(), ReadIds(doc.Fields, "projects").Order());
        return doc;
    }

    // These workspaces have only unkeyed setup writes and no prior workflow deliveries.
    private async Task AssertNoWriteEffects(Guid workspace)
    {
        await using var db = new NpgsqlConnection(fixture.ConnectionString);
        await db.OpenAsync();
        await using var query = new NpgsqlCommand("""
            SELECT ARRAY[
                (SELECT count(*) FROM document_receipts WHERE workspace_id = $1),
                (SELECT count(*) FROM transition_attempts WHERE workspace_id = $1),
                (SELECT count(*) FROM transition_checks WHERE attempt_id IN
                    (SELECT id FROM transition_attempts WHERE workspace_id = $1)),
                (SELECT count(*) FROM revision_notifications WHERE workspace_id = $1)
            ]
            """, db);
        query.Parameters.AddWithValue(workspace);
        Assert.All((long[])(await query.ExecuteScalarAsync())!, count => Assert.Equal(0, count));
    }
}
