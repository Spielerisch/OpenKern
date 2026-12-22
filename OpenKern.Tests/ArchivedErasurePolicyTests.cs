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
    public async Task ArchivedProjectDeletionHonorsTheBlockingRuleAndCurrentLinkPermissions()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var link = definition["documentTypes"]!["issue"]!["fields"]!["project"]!.AsObject();
        link.Remove("onTargetDelete");
        link["readRoles"] = new JsonArray("editor", "receiver");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        definition["roles"]!["targetReader"] = JsonNode.Parse("""
                                                              {"documents":{"project":{"actions":["read"]},"issue":{"actions":["read","readHistory"]}}}
                                                              """);
        definition["claimMappings"]!.AsArray()
            .Add(JsonNode.Parse("""{"claim":"groups","value":"project-readers","role":"targetReader"}"""));
        var workspace = await Activate(host, definition);
        using var owner = host.As("owner", "issue-editors", "issue-admins");
        using var custodian = host.As("custodian", "issue-deleters");
        using var service = host.As("reporting", "issue-services");
        using var targetReader = host.As("target-reader", "project-readers");
        var project = await CreateDocument(owner, workspace, "project", new { name = "Restricted portfolio" });
        var issue = await CreateDocument(owner, workspace, "issue", new { title = "Private issue", project });
        var target = DocumentUrl(workspace, project);
        var source = DocumentUrl(workspace, issue);
        var grantee = new { issuer = WorkspaceApiHost.Issuer, subject = "reporting" };
        using var grant = await owner.PutAsJsonAsync(target + "/read-grants", grantee);
        Assert.Equal(HttpStatusCode.NoContent, grant.StatusCode);
        await Write(owner, HttpMethod.Post, source + "/archive", new { expectedRevision = 1 }, HttpStatusCode.OK);
        await Write(owner, HttpMethod.Post, target + "/archive", new { expectedRevision = 1 }, HttpStatusCode.OK);
        var visible = await service.GetFromJsonAsync<JsonElement>(source);
        Assert.Equal(project, visible.GetProperty("fields").GetProperty("project").GetGuid());
        var key = Guid.NewGuid();
        var delete = new { expectedRevision = 2 };
        using (var blocked = await Send(custodian, HttpMethod.Post, target + "/delete", delete, key))
        {
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
            var error = await blocked.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("deletion_blocked", String(error, "code"));
            Assert.DoesNotContain(issue.ToString(), error.GetRawText());
            Assert.DoesNotContain("Private issue", error.GetRawText());
        }

        Assert.True(JsonElement.DeepEquals(visible, await service.GetFromJsonAsync<JsonElement>(source)));

        link["onTargetDelete"] = "preserve";
        var proposal = await StageMigration(owner, workspace, definition);
        await Write(owner, HttpMethod.Post, ProposalPath(workspace, proposal) + "/apply", new { }, HttpStatusCode.OK);
        await Write(custodian, HttpMethod.Post, target + "/delete", delete, HttpStatusCode.OK, key);
        // The service lost its individual target grant. The other reader retains target access but lacks the field role.
        foreach (var client in new[] { service, targetReader })
        foreach (var path in new[] { source, source + "/revisions/1", source + "/revisions/2", source + "/history" })
        {
            var projected = await client.GetFromJsonAsync<JsonElement>(path);
            Assert.DoesNotContain(project.ToString(), projected.GetRawText());
            Assert.DoesNotContain("\"project\"", projected.GetRawText());
            Assert.DoesNotContain("deletedReferences", projected.GetRawText());
        }

        var kept = await owner.GetFromJsonAsync<JsonElement>(source);
        Assert.Equal(project, kept.GetProperty("fields").GetProperty("project").GetGuid());
        Assert.Equal("project", Assert.Single(kept.GetProperty("deletedReferences").EnumerateArray()).GetString());
        using var restorer = host.As("restorer", "issue-restorers");
        await Write(restorer, HttpMethod.Post, source + "/restore", new { expectedRevision = 2 }, HttpStatusCode.OK);
        var restored = await owner.GetFromJsonAsync<JsonElement>(source);
        Assert.False(restored.GetProperty("archived").GetBoolean());
        Assert.Equal(project, restored.GetProperty("fields").GetProperty("project").GetGuid());
        Assert.Equal("project", Assert.Single(restored.GetProperty("deletedReferences").EnumerateArray()).GetString());
        await Error(await owner.PostAsJsonAsync(DocumentsUrl(workspace), new
        {
            typeId = "issue", fields = new { title = "Should fail", project }
        }), HttpStatusCode.UnprocessableEntity, "invalid_reference");
    }

    [Fact]
    public async Task ArchivedErasureRollsBackWithoutItsAdministrativeAuditAndCanBeRetried()
    {
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, Example("issue-tracker"));
        using var editor = host.As("author", "issue-editors");
        using var custodian = host.As("custodian", "issue-redactors", "issue-deleters");
        using var auditor = host.As("auditor", "issue-audit-readers");
        var project = await CreateDocument(editor, workspace, "project", new { name = "Preserved by rollback" });
        var issue = await CreateDocument(editor, workspace, "issue",
            new { title = "Linked", project, resolution = "Protected value" });
        var source = DocumentUrl(workspace, issue);
        var target = DocumentUrl(workspace, project);
        var redact = new { expectedRevision = 2, fieldId = "resolution" };
        var delete = new { expectedRevision = 2 };
        var redactKey = Guid.NewGuid();
        var deleteKey = Guid.NewGuid();
        var history = $"/api/workspaces/{workspace}/history";
        await Write(editor, HttpMethod.Post, source + "/archive", new { expectedRevision = 1 }, HttpStatusCode.OK);
        await Write(editor, HttpMethod.Post, target + "/archive", new { expectedRevision = 1 }, HttpStatusCode.OK);
        var issueHistory = await editor.GetFromJsonAsync<JsonElement>(source + "/history");
        var projectHistory = await editor.GetFromJsonAsync<JsonElement>(target + "/history");
        var workspaceHistory = await auditor.GetFromJsonAsync<JsonElement>(history);
        await using var db = new NpgsqlConnection(fixture.ConnectionString);
        await db.OpenAsync();
        var stored = await RecordResolutionCopies(db, workspace, issue);
        await using var install = new NpgsqlCommand("""
                                                    CREATE FUNCTION reject_archived_erasure_for_test() RETURNS trigger LANGUAGE plpgsql AS $$
                                                    BEGIN RAISE EXCEPTION 'injected audit failure'; END;
                                                    $$;
                                                    CREATE CONSTRAINT TRIGGER reject_archived_erasure AFTER INSERT ON workspace_history
                                                        DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                                                        WHEN (NEW.action IN ('archived_field_redacted', 'archived_document_deleted'))
                                                        EXECUTE FUNCTION reject_archived_erasure_for_test();
                                                    """, db);
        await install.ExecuteNonQueryAsync();
        try
        {
            using var failedRedaction = await Send(custodian, HttpMethod.Post, source + "/redact", redact, redactKey);
            Assert.Equal(HttpStatusCode.InternalServerError, failedRedaction.StatusCode);
            using var failedDeletion = await Send(custodian, HttpMethod.Post, target + "/delete", delete, deleteKey);
            Assert.Equal(HttpStatusCode.InternalServerError, failedDeletion.StatusCode);
            Assert.Equal(stored, await RecordResolutionCopies(db, workspace, issue));
            Assert.True(JsonElement.DeepEquals(issueHistory,
                await editor.GetFromJsonAsync<JsonElement>(source + "/history")));
            Assert.True(JsonElement.DeepEquals(projectHistory,
                await editor.GetFromJsonAsync<JsonElement>(target + "/history")));
            Assert.True(JsonElement.DeepEquals(workspaceHistory, await auditor.GetFromJsonAsync<JsonElement>(history)));
        }
        finally
        {
            await using var remove = new NpgsqlCommand("""
                                                       DROP TRIGGER reject_archived_erasure ON workspace_history;
                                                       DROP FUNCTION reject_archived_erasure_for_test();
                                                       """, db);
            await remove.ExecuteNonQueryAsync();
        }

        await Write(custodian, HttpMethod.Post, source + "/redact", redact, HttpStatusCode.OK, redactKey);
        await Write(custodian, HttpMethod.Post, target + "/delete", delete, HttpStatusCode.OK, deleteKey);
        Assert.All(await RecordResolutionCopies(db, workspace, issue), count => Assert.Equal(0, count));
        await AssertDeletedProjectRows(db, workspace, issue, project);
    }
}