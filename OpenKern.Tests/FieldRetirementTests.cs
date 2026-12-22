using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task RetiringResolutionPreservesArchivesAndHistoryUnderCurrentPermissions()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var workspace = await Activate(host, definition);
        using var manager = host.As("policy-owner", "issue-admins");
        using var editor = host.As("author", "issue-editors");
        using var service = host.As("reporting", "issue-services");
        var issue = await CreateDocument(editor, workspace, "issue",
            new { title = "Initial", resolution = "Old decision" });
        var active = DocumentUrl(workspace, issue);
        await Write(editor, HttpMethod.Patch, active,
            new { expectedRevision = 1, fields = new { title = "Reviewed", resolution = "New decision" } },
            HttpStatusCode.OK);
        var archived = DocumentUrl(workspace, await CreateDocument(editor, workspace, "issue",
            new { title = "Archived case", resolution = "Archived decision" }));
        await Write(editor, HttpMethod.Post, archived + "/archive", new { expectedRevision = 1 }, HttpStatusCode.OK);
        var capture = await service.GetFromJsonAsync<JsonElement>(archived);
        var editorCapture = await editor.GetFromJsonAsync<JsonElement>(archived);
        var revision = await service.GetFromJsonAsync<JsonElement>(active + "/revisions/2");

        await RetireResolution(manager, workspace, definition);
        Assert.False((await editor.GetFromJsonAsync<JsonElement>(active)).GetProperty("fields")
            .TryGetProperty("resolution", out _));
        await Error(await editor.PatchAsJsonAsync(active, new { fields = new { resolution = "Attempted edit" } }),
            HttpStatusCode.Forbidden);
        Assert.True(JsonElement.DeepEquals(capture, await service.GetFromJsonAsync<JsonElement>(archived)));
        Assert.Equal("Resolution", String(capture.GetProperty("fieldLabels"), "resolution"));
        Assert.Equal("Archived decision", String(capture.GetProperty("fields"), "resolution"));
        Assert.True(JsonElement.DeepEquals(revision,
            await service.GetFromJsonAsync<JsonElement>(active + "/revisions/2")));
        var change = revision.GetProperty("changes").GetProperty("resolution");
        Assert.Equal("Old decision", String(change, "oldValue"));
        Assert.Equal("New decision", String(change, "newValue"));
        var retired = $"/api/workspaces/{workspace}/retired-fields";
        var field = Assert.Single((await manager.GetFromJsonAsync<JsonElement>(retired)).EnumerateArray());
        Assert.Equal("resolution", String(field, "fieldId"));
        Assert.Equal(new[] { "closer", "editor", "receiver" },
            field.GetProperty("readRoles").EnumerateArray().Select(role => role.GetString()).Order().ToArray());
        var access = retired + "/issue/resolution/access";
        var restriction = new { readRoles = new[] { "editor" } };
        await Error(await editor.PutAsJsonAsync(access, restriction), HttpStatusCode.Forbidden);
        await Write(manager, HttpMethod.Put, access, restriction, HttpStatusCode.OK);

        foreach (var path in new[]
                 {
                     archived, archived + "/history", archived + "/revisions/2", active + "/history",
                     active + "/revisions/2"
                 })
        {
            var filtered = await service.GetFromJsonAsync<JsonElement>(path);
            Assert.DoesNotContain("resolution", filtered.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("decision", filtered.GetRawText());
            Assert.Contains(path.StartsWith(archived, StringComparison.Ordinal) ? "Archived case" : "Reviewed",
                filtered.GetRawText());
            await Error(await manager.GetAsync(path), HttpStatusCode.Forbidden);
        }

        Assert.True(JsonElement.DeepEquals(editorCapture, await editor.GetFromJsonAsync<JsonElement>(archived)));
        Assert.True(JsonElement.DeepEquals(revision,
            await editor.GetFromJsonAsync<JsonElement>(active + "/revisions/2")));
        await Write(editor, HttpMethod.Patch, active,
            new { expectedRevision = 2, fields = new { title = "Edited after retirement" } }, HttpStatusCode.OK);
        await Write(editor, HttpMethod.Post, active + "/archive", new { expectedRevision = 3 }, HttpStatusCode.OK);
        foreach (var path in new[] { active, active + "/revisions/3", active + "/revisions/4" })
        {
            var postRetirement = await editor.GetFromJsonAsync<JsonElement>(path);
            Assert.DoesNotContain("resolution", postRetirement.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Edited after retirement", postRetirement.GetRawText());
        }

        Assert.True(JsonElement.DeepEquals(revision,
            await editor.GetFromJsonAsync<JsonElement>(active + "/revisions/2")));
        using var restorer = host.As("records", "issue-restorers");
        await Write(restorer, HttpMethod.Post, archived + "/restore", new { expectedRevision = 2 }, HttpStatusCode.OK);
        var restored = await editor.GetFromJsonAsync<JsonElement>(archived + "/revisions/3");
        Assert.Equal("restore", String(restored, "action"));
        Assert.DoesNotContain("resolution", restored.GetRawText(), StringComparison.OrdinalIgnoreCase);
        var beforeRestore = await editor.GetFromJsonAsync<JsonElement>(archived + "/revisions/2");
        Assert.Equal("Archived decision", String(beforeRestore.GetProperty("fields"), "resolution"));

        var reused = ProposalPath(workspace, await StageMigration(manager, workspace, definition));
        var blocked = await manager.GetFromJsonAsync<JsonElement>(reused);
        Assert.False(blocked.GetProperty("ready").GetBoolean());
        Assert.Contains(blocked.GetProperty("definitionIssues").EnumerateArray(),
            entry => String(entry, "code") == "retired_field_id");
        using var auditor = host.As("auditor", "issue-audit-readers");
        var history = await auditor.GetFromJsonAsync<JsonElement>($"/api/workspaces/{workspace}/history");
        foreach (var action in new[] { "field_retired", "retired_field_policy_changed" })
        {
            var entry = Assert.Single(history.EnumerateArray(), item => String(item, "action") == action);
            Assert.Equal("policy-owner", String(entry, "actorSubject"));
            Assert.Equal("issue", String(entry, "typeId"));
            Assert.Equal("resolution", String(entry, "fieldId"));
            if (action == "retired_field_policy_changed")
            {
                Assert.Equal(new[] { "closer", "editor", "receiver" },
                    entry.GetProperty("previousReadRoles").EnumerateArray().Select(role => role.GetString()).Order()
                        .ToArray());
                Assert.Equal("editor", Assert.Single(entry.GetProperty("readRoles").EnumerateArray()).GetString());
            }
        }

        Assert.DoesNotContain("decision", history.GetRawText());
    }

    private static async Task RetireResolution(HttpClient manager, Guid workspace, JsonNode definition)
    {
        var candidate = definition.DeepClone();
        var issue = candidate["documentTypes"]!["issue"]!;
        issue["fields"]!.AsObject().Remove("resolution");
        issue["workflow"]!["transitions"]!["close"]!.AsObject().Remove("requiredFields");
        var proposal = ProposalPath(workspace, await StageMigration(manager, workspace, candidate));
        var preview = await manager.GetFromJsonAsync<JsonElement>(proposal);
        Assert.True(preview.GetProperty("ready").GetBoolean(), preview.GetRawText());
        var retiring = Assert.Single(preview.GetProperty("retiringFields").EnumerateArray());
        Assert.Equal("issue", String(retiring, "typeId"));
        Assert.Equal("resolution", String(retiring, "fieldId"));
        await Write(manager, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);
    }
}