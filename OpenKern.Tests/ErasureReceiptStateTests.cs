using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task AnErasedIssueReceiptHonorsTheCurrentComplianceStateRestriction()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["roles"]!["deleter"]!["documents"]!["issue"] = JsonNode.Parse("""{"actions":["deleteArchived"]}""");
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors");
        using var admin = host.As("admin", "issue-admins");
        using var custodian = host.As("custodian", "issue-deleters", "issue-redactors");
        var id = await CreateDocument(editor, workspace, "issue",
            new { title = "Retain only the receipts", resolution = "private" });
        var issue = DocumentUrl(workspace, id);
        await Write(editor, HttpMethod.Post, issue + "/archive", new { expectedRevision = 1 }, HttpStatusCode.OK);
        var redaction = new { expectedRevision = 2, fieldId = "resolution" };
        var deletion = new { expectedRevision = 3 };
        var redactKey = Guid.NewGuid();
        var deleteKey = Guid.NewGuid();
        var redacted = await Write(custodian, HttpMethod.Post, issue + "/redact", redaction, HttpStatusCode.OK,
            redactKey);
        var deleted = await Write(custodian, HttpMethod.Post, issue + "/delete", deletion, HttpStatusCode.OK,
            deleteKey);

        async Task RestrictTo(HttpClient client, string? state)
        {
            var type = definition["documentTypes"]!["issue"]!.AsObject();
            if (state is null) type.Remove("actionStates");
            else
                type["actionStates"] = new JsonObject
                {
                    ["deleteArchived"] = new JsonArray(state), ["redactArchived"] = new JsonArray(state)
                };
            var proposal = await StageMigration(client, workspace, definition);
            await Write(client, HttpMethod.Post, ProposalPath(workspace, proposal) + "/apply", new { },
                HttpStatusCode.OK);
        }

        await RestrictTo(admin, "inReview");
        await Error(await Send(custodian, HttpMethod.Post, issue + "/delete", deletion, deleteKey),
            HttpStatusCode.Forbidden);
        await Error(await Send(custodian, HttpMethod.Post, issue + "/redact", redaction, redactKey),
            HttpStatusCode.Forbidden);
        await RestrictTo(admin, "todo");
        Assert.True(JsonElement.DeepEquals(deleted,
            await Write(custodian, HttpMethod.Post, issue + "/delete", deletion, HttpStatusCode.OK, deleteKey)));
        Assert.True(JsonElement.DeepEquals(redacted,
            await Write(custodian, HttpMethod.Post, issue + "/redact", redaction, HttpStatusCode.OK, redactKey)));
        await Error(await Send(custodian, HttpMethod.Post, issue + "/delete", new { expectedRevision = 4 }, deleteKey),
            HttpStatusCode.Conflict, "request_id_reused");

        await using var database = new NpgsqlConnection(fixture.ConnectionString);
        await database.OpenAsync();
        // Receipts predating this column have no state evidence. Simulate one after verifying the new keyed digests.
        await using var legacy = new NpgsqlCommand("""
                                                   UPDATE document_receipts SET archived_state_digest=NULL
                                                   WHERE workspace_id=$1 AND document_id=$2 AND request_id=ANY($3) AND octet_length(archived_state_digest)=32
                                                   """, database);
        legacy.Parameters.AddWithValue(workspace);
        legacy.Parameters.AddWithValue(id);
        legacy.Parameters.AddWithValue(new[] { redactKey, deleteKey });
        Assert.Equal(2, await legacy.ExecuteNonQueryAsync());
        await Error(await Send(custodian, HttpMethod.Post, issue + "/delete", deletion, deleteKey),
            HttpStatusCode.Forbidden);
        await RestrictTo(admin, null);
        Assert.True(JsonElement.DeepEquals(deleted,
            await Write(custodian, HttpMethod.Post, issue + "/delete", deletion, HttpStatusCode.OK, deleteKey)));
    }
}