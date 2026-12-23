using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task ActiveMigrationRevalidatesNewDocumentsAndRollsBackMappedRevisionsOnCommitFailure()
    {
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, Example("issue-tracker"));
        using var owner = host.As("lukas", "issue-admins", "issue-editors");
        var issue = await IssueInReview(owner, workspace);
        var url = DocumentUrl(workspace, issue);
        await Write(owner, HttpMethod.Patch, url, new { fields = new { resolution = "Eligible" } }, HttpStatusCode.OK);
        var before = await owner.GetFromJsonAsync<JsonElement>(url);
        var candidate = RenameReview(Example("issue-tracker"));
        candidate["documentTypes"]!["issue"]!["fields"]!["resolution"]!["required"] = true;
        candidate["documentTypes"]!["issue"]!["fields"]!["assignee"]!["required"] = true;
        var path = ProposalPath(workspace, await StageMigration(owner, workspace, candidate));
        await SaveReviewMapping(owner, path);
        using var backfill = await owner.PutReviewedAsync(path + "/backfills",
            new { typeId = "issue", fieldId = "assignee", value = "triage" });
        backfill.EnsureSuccessStatusCode();
        Assert.True((await owner.GetFromJsonAsync<JsonElement>(path)).GetProperty("ready").GetBoolean());

        var later = await CreateIssue(owner, workspace, "Created after preview under version one");
        var blocked = await BlockedProblem(owner, path);
        Assert.Contains(Diagnostics(blocked), d => d.GetProperty("documentId").GetGuid() == later &&
                                                   String(d, "code") == "required_field");
        Assert.True(JsonElement.DeepEquals(before, await owner.GetFromJsonAsync<JsonElement>(url)));
        await Write(owner, HttpMethod.Patch, DocumentUrl(workspace, later),
            new { fields = new { resolution = "Now eligible" } }, HttpStatusCode.OK);

        await using var observer = new NpgsqlConnection(fixture.ConnectionString);
        await observer.OpenAsync();
        await using var install = new NpgsqlCommand("""
                                                    CREATE FUNCTION reject_migration_for_test() RETURNS trigger LANGUAGE plpgsql AS $$
                                                    BEGIN RAISE EXCEPTION 'injected migration failure'; END; $$;
                                                    CREATE CONSTRAINT TRIGGER reject_migration AFTER INSERT ON workspace_history
                                                        DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.version = 2)
                                                        EXECUTE FUNCTION reject_migration_for_test();
                                                    """, observer);
        await install.ExecuteNonQueryAsync();
        try
        {
            using var failed = await owner.ApplyReviewedAsync(path);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.Equal(1,
                (await owner.GetFromJsonAsync<JsonElement>(DefinitionUrl(workspace))).GetProperty("version")
                .GetInt32());
            Assert.True(JsonElement.DeepEquals(before, await owner.GetFromJsonAsync<JsonElement>(url)));
            Assert.Equal(4, (await owner.GetFromJsonAsync<JsonElement>(url + "/history")).GetArrayLength());
            Assert.True((await owner.GetFromJsonAsync<JsonElement>(path)).GetProperty("ready").GetBoolean());
        }
        finally
        {
            await using var uninstall = new NpgsqlCommand("""
                                                          DROP TRIGGER reject_migration ON workspace_history;
                                                          DROP FUNCTION reject_migration_for_test();
                                                          """, observer);
            await uninstall.ExecuteNonQueryAsync();
        }

        await Write(owner, HttpMethod.Post, path + "/apply", new { }, HttpStatusCode.OK);
        Assert.Equal("awaitingApproval", String(await owner.GetFromJsonAsync<JsonElement>(url), "state"));
        Assert.Equal(5, (await owner.GetFromJsonAsync<JsonElement>(url + "/history")).GetArrayLength());
        var backfilled = await owner.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, later));
        Assert.Equal(3, Revision(backfilled));
        Assert.Equal("triage", String(backfilled.GetProperty("fields"), "assignee"));
    }

    [Fact]
    public async Task ActiveMigrationDiscardsObsoletePendingChecksAndAcceptsUnchangedTransitions()
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var original = Example("issue-tracker");
        original["documentTypes"]!["issue"]!["workflow"]!["transitions"]!["review"]!["checks"] =
            new JsonArray("issue-review");
        var workspace = await Activate(host, original, receiver);
        using var operatorClient = host.As("operator", "issue-admins", "issue-editors");
        using var service = host.As("purchasing", "issue-services");
        var obsolete = await CreateIssue(operatorClient, workspace, "Review queued");
        var obsoletePath = DocumentUrl(workspace, obsolete);
        await Transition(operatorClient, obsoletePath, "start", 1);
        var attempt = await Write(operatorClient, HttpMethod.Post, obsoletePath + "/transitions/review",
            new { expectedRevision = 2, fields = new { title = "Proposed title" } }, HttpStatusCode.Accepted);
        var removedCheck = await receiver.NextCheck();
        var checkPath = $"/api/workspaces/{workspace}/checks/{removedCheck.Id}";
        Assert.Equal("Proposed title",
            String((await service.GetFromJsonAsync<JsonElement>(checkPath)).GetProperty("fields"), "title"));

        var kept = await CreateIssue(operatorClient, workspace, "Close queued");
        var keptPath = DocumentUrl(workspace, kept);
        await Transition(operatorClient, keptPath, "start", 1);
        await Write(operatorClient, HttpMethod.Post, keptPath + "/transitions/close",
            new { fields = new { resolution = "Ready" } }, HttpStatusCode.Accepted);
        var keptCheck = await receiver.NextCheck();

        var candidate = RenameReview(original);
        var path = ProposalPath(workspace, await StageMigration(operatorClient, workspace, candidate));
        await Write(operatorClient, HttpMethod.Post, path + "/apply", new { }, HttpStatusCode.OK);
        var audit = await operatorClient.GetFromJsonAsync<JsonElement>(obsoletePath + "/attempts/" +
                                                                       attempt.GetProperty("attemptId").GetGuid());
        Assert.Equal("cancelled", String(audit, "status"));
        await Error(await service.GetAsync(checkPath), HttpStatusCode.NotFound);
        removedCheck.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        keptCheck.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        Assert.Equal(kept, (await receiver.NextNotification()).GetProperty("documentId").GetGuid());
        Assert.Equal("done", String(await operatorClient.GetFromJsonAsync<JsonElement>(keptPath), "state"));
        var unchanged = await operatorClient.GetFromJsonAsync<JsonElement>(obsoletePath);
        Assert.Equal("inProgress", String(unchanged, "state"));
        Assert.Equal("Review queued", String(unchanged.GetProperty("fields"), "title"));
        Assert.Equal(2, Revision(unchanged));
        Assert.Equal(0L, await NotificationCount(workspace, obsolete));
        await Write(operatorClient, HttpMethod.Patch, obsoletePath,
            new { expectedRevision = 2, fields = new { title = "Released" } }, HttpStatusCode.OK);

        // A bulk mapping can move an attempt's source even when its named edge survives unchanged.
        var close = await Write(operatorClient, HttpMethod.Post, obsoletePath + "/transitions/close",
            new { expectedRevision = 3, fields = new { resolution = "Staged only" } }, HttpStatusCode.Accepted);
        var closeCheck = await receiver.NextCheck();
        var remapPath = ProposalPath(workspace, await StageMigration(operatorClient, workspace, candidate));
        var map = new { mappings = new[] { new { typeId = "issue", from = "inProgress", to = "todo" } } };
        using var saved = await operatorClient.PutReviewedAsync(remapPath + "/mappings", map);
        saved.EnsureSuccessStatusCode();
        await Write(operatorClient, HttpMethod.Post, remapPath + "/apply", new { }, HttpStatusCode.OK);
        Assert.Equal("cancelled", String(await operatorClient.GetFromJsonAsync<JsonElement>(
            obsoletePath + "/attempts/" + close.GetProperty("attemptId").GetGuid()), "status"));
        await Error(await service.GetAsync($"/api/workspaces/{workspace}/checks/{closeCheck.Id}"),
            HttpStatusCode.NotFound);
        closeCheck.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        var remapped = await operatorClient.GetFromJsonAsync<JsonElement>(obsoletePath);
        Assert.Equal("todo", String(remapped, "state"));
        Assert.False(remapped.GetProperty("fields").TryGetProperty("resolution", out _));
        await Transition(operatorClient, obsoletePath, "start", 4);
    }

    [Fact]
    public async Task ActiveMigrationRebasesIndependentProposalsAndHoldsConflictingCandidates()
    {
        await using var host = fixture.OpenHost(false);
        var original = Example("issue-tracker");
        var workspace = await Activate(host, original);
        using var operatorClient = host.As("operator", "issue-admins");
        var rename = original.DeepClone();
        rename["documentTypes"]!["issue"]!["fields"]!["title"]!["label"] = "Summary";
        var renamePath = ProposalPath(workspace, await StageMigration(operatorClient, workspace, rename));
        var independent = original.DeepClone();
        independent["documentTypes"]!["issue"]!["fields"]!["flagged"] =
            JsonNode.Parse("""{"label":"Flagged","type":"boolean"}""");
        var independentPath = ProposalPath(workspace, await StageMigration(operatorClient, workspace, independent));
        var conflicting = original.DeepClone();
        conflicting["documentTypes"]!["issue"]!["fields"]!["title"]!["label"] = "Subject";
        var conflictingPath = ProposalPath(workspace, await StageMigration(operatorClient, workspace, conflicting));
        await Write(operatorClient, HttpMethod.Post, renamePath + "/apply", new { }, HttpStatusCode.OK);
        var revalidated = await operatorClient.GetFromJsonAsync<JsonElement>(independentPath);
        Assert.True(revalidated.GetProperty("ready").GetBoolean());
        await Write(operatorClient, HttpMethod.Post, independentPath + "/apply", new { }, HttpStatusCode.OK);
        var live = await operatorClient.GetFromJsonAsync<JsonElement>(DefinitionUrl(workspace));
        Assert.Equal(3, live.GetProperty("version").GetInt32());
        var fields = live.GetProperty("definition").GetProperty("documentTypes").GetProperty("issue")
            .GetProperty("fields");
        Assert.Equal("Summary", String(fields.GetProperty("title"), "label"));
        Assert.Equal("boolean", String(fields.GetProperty("flagged"), "type"));
        Assert.False((await operatorClient.GetFromJsonAsync<JsonElement>(conflictingPath)).GetProperty("ready")
            .GetBoolean());
        await Error(await operatorClient.ApplyReviewedAsync(conflictingPath), HttpStatusCode.Conflict);
        Assert.True(JsonElement.DeepEquals(live,
            await operatorClient.GetFromJsonAsync<JsonElement>(DefinitionUrl(workspace))));
    }

    [Fact]
    public async Task ActiveMigrationPreservesIndependentNewViewsAndClaimBindingsAndHoldsOverlappingBindings()
    {
        await using var host = fixture.OpenHost(false);
        var original = Example("issue-tracker");
        var view = original["views"]!["myOpenIssues"]!.DeepClone();
        original.AsObject().Remove("views");
        var workspace = await Activate(host, original);
        using var admin = host.As("operator", "issue-admins");

        async Task<string> Stage(HttpClient client, string viewId, string group, string role)
        {
            var candidate = original.DeepClone();
            candidate["views"] = new JsonObject { [viewId] = view.DeepClone() };
            candidate["claimMappings"]!.AsArray().Add(new JsonObject
                { ["claim"] = "groups", ["value"] = "shared-readers", ["role"] = "reviewer" });
            candidate["claimMappings"]!.AsArray().Add(new JsonObject
                { ["claim"] = "groups", ["value"] = group, ["role"] = role });
            return ProposalPath(workspace, await StageMigration(client, workspace, candidate));
        }

        var first = await Stage(admin, "first", "new-reviewers", "reviewer");
        var independent = await Stage(admin, "second", "new-editors", "editor");
        var conflict = await Stage(admin, "third", "new-reviewers", "admin");
        await Write(admin, HttpMethod.Post, first + "/apply", new { }, HttpStatusCode.OK);
        await Write(admin, HttpMethod.Post, independent + "/apply", new { }, HttpStatusCode.OK);
        var blocked = await admin.GetFromJsonAsync<JsonElement>(conflict);
        Assert.Contains(blocked.GetProperty("definitionIssues").EnumerateArray(), i =>
            String(i, "code") == "definition_conflict" && String(i, "path") == "/claimMappings");
        await Error(await admin.ApplyReviewedAsync(conflict), HttpStatusCode.Conflict,
            "proposal_blocked");
        using var reviewer = host.As("mira", "new-reviewers");
        var live = (await reviewer.GetFromJsonAsync<JsonElement>(DefinitionUrl(workspace))).GetProperty("definition");
        Assert.Equal(new[] { "first", "second" },
            live.GetProperty("views").EnumerateObject().Select(p => p.Name).Order());
        var mappings = live.GetProperty("claimMappings").EnumerateArray().ToArray();
        Assert.Single(mappings, m => String(m, "value") == "shared-readers" && String(m, "role") == "reviewer");
        Assert.Contains(mappings, m => String(m, "value") == "new-editors" && String(m, "role") == "editor");
        Assert.DoesNotContain(mappings, m => String(m, "value") == "new-reviewers" && String(m, "role") == "admin");
    }
}
