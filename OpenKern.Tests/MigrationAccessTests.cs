using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task ProposalListingAndRevisionProtectAReviewedMigration()
    {
        await using var host = fixture.OpenHost(false);
        var original = Example("issue-tracker");
        var workspace = await Activate(host, original);
        using var owner = host.As("owner", "issue-admins");
        using var reviewer = host.As("reviewer", "issue-reviewers");
        using var assignee = host.As("assignee", "issue-assignees");
        var candidate = RenameReview(original);
        var id = await StageMigration(owner, workspace, candidate);
        var path = ProposalPath(workspace, id);
        var pending = await reviewer.GetFromJsonAsync<JsonElement>(ProposalCollection(workspace));
        Assert.Equal(id, Assert.Single(pending.EnumerateArray()).GetProperty("proposalId").GetGuid());
        await Error(await assignee.GetAsync(ProposalCollection(workspace)), HttpStatusCode.Forbidden);
        var preview = await reviewer.GetFromJsonAsync<JsonElement>(path);
        Assert.False(preview.GetProperty("canApply").GetBoolean());
        var revision = preview.GetProperty("revision").GetString()!;

        async Task<HttpResponseMessage> Reviewed(HttpClient client, HttpMethod method, string url, object payload,
            string token)
        {
            using var request = new HttpRequestMessage(method, url);
            request.Content = JsonContent.Create(payload);
            request.Headers.IfMatch.ParseAdd($"\"{token}\"");
            return await client.SendAsync(request);
        }

        var mappings = new
            { mappings = new[] { new { typeId = "issue", from = "inReview", to = "awaitingApproval" } } };
        await Error(await owner.PutAsJsonAsync(path, candidate),
            HttpStatusCode.PreconditionRequired, "proposal_revision_required");
        await Error(await owner.PutAsJsonAsync(path + "/mappings", mappings),
            HttpStatusCode.PreconditionRequired, "proposal_revision_required");
        await Error(await owner.PutAsJsonAsync(path + "/backfills",
                new { typeId = "issue", fieldId = "assignee", value = "triage" }),
            HttpStatusCode.PreconditionRequired, "proposal_revision_required");
        await Error(await owner.PostAsJsonAsync(path + "/apply", new { }),
            HttpStatusCode.PreconditionRequired, "proposal_revision_required");
        await Error(await Reviewed(owner, HttpMethod.Post, path + "/apply", mappings, revision),
            HttpStatusCode.Conflict, "mappings_not_reviewed");
        using var saved = await Reviewed(owner, HttpMethod.Put, path + "/mappings", mappings, revision);
        saved.EnsureSuccessStatusCode();
        await Error(await Reviewed(owner, HttpMethod.Put, path, candidate, revision), HttpStatusCode.PreconditionFailed,
            "proposal_changed");
        await Error(
            await Reviewed(owner, HttpMethod.Put, path + "/mappings", new { mappings = Array.Empty<object>() }, revision),
            HttpStatusCode.PreconditionFailed);
        await Error(await Reviewed(owner, HttpMethod.Post, path + "/apply", new { }, revision),
            HttpStatusCode.PreconditionFailed);
        var current = await owner.GetFromJsonAsync<JsonElement>(path);
        Assert.True(current.GetProperty("canApply").GetBoolean());
        Assert.Single(current.GetProperty("mappings").EnumerateArray());
        var currentRevision = current.GetProperty("revision").GetString()!;
        Assert.NotEqual(revision, currentRevision);
        var overrideMappings = new { mappings = new[] { new { typeId = "issue", from = "inReview", to = "todo" } } };
        await Error(await Reviewed(owner, HttpMethod.Post, path + "/apply", overrideMappings, currentRevision),
            HttpStatusCode.Conflict, "mappings_not_reviewed");
        await Error(await Reviewed(owner, HttpMethod.Post, path + "/apply",
                new { mappings = Array.Empty<object>() }, currentRevision),
            HttpStatusCode.Conflict, "mappings_not_reviewed");
        Assert.True(JsonElement.DeepEquals(current, await owner.GetFromJsonAsync<JsonElement>(path)));
        using var applied = await Reviewed(owner, HttpMethod.Post, path + "/apply", new { }, currentRevision);
        applied.EnsureSuccessStatusCode();
        Assert.Empty((await reviewer.GetFromJsonAsync<JsonElement>(ProposalCollection(workspace))).EnumerateArray());
    }

    [Fact]
    public async Task ActiveMigrationDisclosesOnlyIndependentDiagnosticsAllowedByCurrentDocumentAndFieldGrants()
    {
        await using var host = fixture.OpenHost(false);
        var original = Example("issue-tracker");
        original["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        var workspace = await Activate(host, original);
        using var steward = host.As("steward", "issue-admins", "issue-editors");
        using var reviewer = host.As("scoped-reviewer", "issue-reviewers");
        using var configOnly = host.As("config", "issue-admins");
        var visibleId = await IssueInReview(steward, workspace);
        var hiddenId = await IssueInReview(steward, workspace);
        var directGrant = new { issuer = WorkspaceApiHost.Issuer, subject = "scoped-reviewer" };
        var grantPath = DocumentUrl(workspace, visibleId) + "/read-grants";
        using var granted = await steward.PutAsJsonAsync(grantPath, directGrant);
        Assert.Equal(HttpStatusCode.NoContent, granted.StatusCode);
        await Error(await reviewer.GetAsync(DocumentUrl(workspace, hiddenId)), HttpStatusCode.Forbidden);

        var candidate = RenameReview(original);
        // Candidate would let the reviewer see every issue and its Resolution. All disclosure must use live rules.
        candidate["roles"]!["reviewer"]!["documents"] = JsonNode.Parse("""{"issue":{"actions":["read"]}}""");
        var resolution = candidate["documentTypes"]!["issue"]!["fields"]!["resolution"]!;
        resolution["readRoles"]!.AsArray().Add("reviewer");
        resolution["required"] = true;
        var path = ProposalPath(workspace, await StageMigration(steward, workspace, candidate));

        var complete = await steward.GetFromJsonAsync<JsonElement>(path);
        Assert.False(complete.GetProperty("ready").GetBoolean());
        foreach (var id in new[] { visibleId, hiddenId })
        {
            var rows = Diagnostics(complete).Where(d => d.GetProperty("documentId").GetGuid() == id).ToArray();
            Assert.Contains(rows, row => String(row, "code") == "state_mapping_required");
            Assert.Contains(rows,
                row => String(row, "code") == "required_field" && String(row, "field") == "resolution");
        }

        var limited = await reviewer.GetFromJsonAsync<JsonElement>(path);
        Assert.False(limited.GetProperty("ready").GetBoolean());
        var only = Assert.Single(Diagnostics(limited));
        Assert.Equal(visibleId, only.GetProperty("documentId").GetGuid());
        Assert.Equal("state_mapping_required", String(only, "code"));
        Assert.DoesNotContain("resolution", only.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(hiddenId.ToString(), limited.GetRawText());
        Assert.DoesNotContain("ISS-2", limited.GetRawText());
        Assert.DoesNotContain("Confidential review title", limited.GetRawText());
        var noData = await configOnly.GetFromJsonAsync<JsonElement>(path);
        Assert.False(noData.GetProperty("ready").GetBoolean());
        Assert.Empty(Diagnostics(noData));
        foreach (var id in new[] { visibleId, hiddenId }) Assert.DoesNotContain(id.ToString(), noData.GetRawText());

        // A hidden failure disappears on the readable issue and another hidden row is created. Neither alters its visible preview.
        await Write(steward, HttpMethod.Patch, DocumentUrl(workspace, visibleId),
            new { fields = new { resolution = "Sensitive decision" } }, HttpStatusCode.OK);
        var another = await CreateIssue(steward, workspace, "Completely hidden");
        var refreshed = await reviewer.GetFromJsonAsync<JsonElement>(path);
        Assert.True(JsonElement.DeepEquals(limited, refreshed));
        Assert.DoesNotContain(another.ToString(), refreshed.GetRawText());
        Assert.True(JsonElement.DeepEquals(noData, await configOnly.GetFromJsonAsync<JsonElement>(path)));

        using var forbidden = await reviewer.ApplyReviewedAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var denial = await forbidden.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(denial.TryGetProperty("ready", out _));
        Assert.False(denial.TryGetProperty("diagnostics", out _));
        var blocked = await BlockedProblem(configOnly, path);
        Assert.DoesNotContain(visibleId.ToString(), blocked.GetRawText());
        Assert.DoesNotContain(hiddenId.ToString(), blocked.GetRawText());
        Assert.DoesNotContain("resolution", blocked.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("inReview", blocked.GetRawText());
        var actionable = await BlockedProblem(steward, path);
        Assert.Contains(Diagnostics(actionable), d => d.GetProperty("documentId").GetGuid() == hiddenId &&
                                                      String(d, "code") == "required_field");

        using var revoked = await Send(steward, HttpMethod.Delete, grantPath, directGrant);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        var afterRevoke = await reviewer.GetFromJsonAsync<JsonElement>(path);
        Assert.Empty(Diagnostics(afterRevoke));
        Assert.DoesNotContain(visibleId.ToString(), afterRevoke.GetRawText());
        Assert.False(afterRevoke.GetProperty("ready").GetBoolean());
    }

    [Fact]
    public async Task ActiveMigrationHidesTheOtherParticipantInAUniquenessFailure()
    {
        await using var host = fixture.OpenHost(false);
        var original = Example("issue-tracker");
        original["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        var workspace = await Activate(host, original);
        using var owner = host.As("owner", "issue-admins", "issue-editors");
        using var reviewer = host.As("partial", "issue-reviewers");
        var first = await CreateIssue(owner, workspace, "Duplicated title");
        var second = await CreateIssue(owner, workspace, "Duplicated title");
        var grant = new { issuer = WorkspaceApiHost.Issuer, subject = "partial" };
        using var grantOne = await owner.PutAsJsonAsync(DocumentUrl(workspace, first) + "/read-grants", grant);
        Assert.Equal(HttpStatusCode.NoContent, grantOne.StatusCode);
        var candidate = original.DeepClone();
        candidate["documentTypes"]!["issue"]!["unique"] = JsonNode.Parse("""[["title"]]""");
        var path = ProposalPath(workspace, await StageMigration(owner, workspace, candidate));
        var cut = await reviewer.GetFromJsonAsync<JsonElement>(path);
        Assert.False(cut.GetProperty("ready").GetBoolean());
        Assert.Empty(Diagnostics(cut));
        Assert.DoesNotContain(second.ToString(), cut.GetRawText());
        using var grantTwo = await owner.PutAsJsonAsync(DocumentUrl(workspace, second) + "/read-grants", grant);
        Assert.Equal(HttpStatusCode.NoContent, grantTwo.StatusCode);
        var failures = Diagnostics(await reviewer.GetFromJsonAsync<JsonElement>(path));
        Assert.Equal(new[] { first, second }.Order(),
            failures.Where(d => String(d, "code") == "unique_conflict")
                .Select(d => d.GetProperty("documentId").GetGuid()).Order());
        await Write(owner, HttpMethod.Patch, DocumentUrl(workspace, second),
            new { fields = new { title = "Distinct title" } }, HttpStatusCode.OK);
        await Write(owner, HttpMethod.Post, path + "/apply", new { }, HttpStatusCode.OK);
        await Error(
            await owner.PostAsJsonAsync(DocumentsUrl(workspace),
                new { typeId = "issue", fields = new { title = "Duplicated title" } }),
            HttpStatusCode.Conflict, "unique_conflict");
    }

    private static async Task<JsonElement> BlockedProblem(HttpClient caller, string proposalPath)
    {
        using var failed = await caller.ApplyReviewedAsync(proposalPath);
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        Assert.Equal("application/problem+json", failed.Content.Headers.ContentType?.MediaType);
        var problem = await failed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("proposal_blocked", String(problem, "code"));
        Assert.False(string.IsNullOrWhiteSpace(String(problem, "traceId")));
        return problem;
    }
}
