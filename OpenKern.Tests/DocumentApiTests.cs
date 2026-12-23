using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests(WorkspaceApiFixture fixture) : IClassFixture<WorkspaceApiFixture>
{
    [Fact]
    public async Task CommittedEditsProduceStableNumbersAndFieldFilteredRevisionHistory()
    {
        var definition = Example("issue-tracker");
        definition["roles"]!["auditor"] =
            JsonNode.Parse("""{"documents":{"issue":{"actions":["read","readHistory"]}}}""");
        definition["claimMappings"]!.AsArray()
            .Add(JsonNode.Parse("""{"claim":"groups","value":"issue-auditors","role":"auditor"}"""));
        await using var host = fixture.OpenHost();
        var workspace = await Activate(host, definition);
        using var editor = host.As("lukas", "issue-editors");
        var document = await CreateIssue(editor, workspace, "Wrong label");
        var url = DocumentUrl(workspace, document);
        var current = await editor.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal("todo", String(current, "state"));
        Assert.Equal("ISS-1", String(current, "number"));
        Assert.Equal(1, Revision(current));

        using var reviewer = host.As("finance", "issue-reviewers");
        await Error(await reviewer.GetAsync(url), HttpStatusCode.Forbidden);
        using var closer = host.As("closer", "issue-closers");
        await Error(await closer.PatchAsJsonAsync(url, new { fields = new { title = "changed" } }),
            HttpStatusCode.Forbidden);
        await Error(await closer.GetAsync(url + "/history"), HttpStatusCode.Forbidden);
        await Error(await editor.PatchAsJsonAsync(url, new { fields = new { title = 123 } }),
            HttpStatusCode.UnprocessableEntity);

        await Write(editor, HttpMethod.Patch, url, new
        {
            expectedRevision = 1, fields = new { title = "Correct label", resolution = "confidential outcome" }
        }, HttpStatusCode.OK);
        await Write(editor, HttpMethod.Patch, url,
            new { expectedRevision = 2, fields = new { title = "Current label" } }, HttpStatusCode.OK);
        await Write(editor, HttpMethod.Patch, url,
            new { expectedRevision = 3, fields = new { resolution = "confidential correction" } }, HttpStatusCode.OK);

        var revision = await editor.GetFromJsonAsync<JsonElement>(url + "/revisions/2");
        Assert.Equal("Correct label", String(revision.GetProperty("fields"), "title"));
        Assert.Equal("edit", String(revision, "action"));
        Assert.Equal("lukas", String(revision, "actorSubject"));
        Assert.Equal(WorkspaceApiHost.Issuer, String(revision, "actorIssuer"));
        Assert.True(revision.GetProperty("at").GetDateTimeOffset() > DateTimeOffset.UnixEpoch);
        var change = revision.GetProperty("changes").GetProperty("title");
        Assert.Equal("Wrong label", String(change, "oldValue"));
        Assert.Equal("Correct label", String(change, "newValue"));

        using var auditor = host.As("auditor", "issue-auditors");
        Assert.DoesNotContain("resolution", (await auditor.GetFromJsonAsync<JsonElement>(url)).GetRawText(),
            StringComparison.OrdinalIgnoreCase);
        var redacted = await auditor.GetFromJsonAsync<JsonElement>(url + "/revisions/2");
        Assert.DoesNotContain("resolution", redacted.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("confidential outcome", redacted.GetRawText());
        Assert.Equal("Correct label", String(redacted.GetProperty("changes").GetProperty("title"), "newValue"));
        var history = await auditor.GetFromJsonAsync<JsonElement>(url + "/history");
        Assert.Equal(new long[] { 1, 2, 3 }, history.EnumerateArray().Select(Revision).Order().ToArray());
        Assert.DoesNotContain("confidential outcome", history.GetRawText());
        Assert.DoesNotContain("resolution", history.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("confidential correction", history.GetRawText());
    }

    [Fact]
    public async Task RacingRetriesAndStaleEditsCommitOneRevisionAndReplayAfterRestart()
    {
        var key = Guid.NewGuid();
        var editKey = Guid.NewGuid();
        var create = new { typeId = "issue", fields = new { title = "Original", resolution = "Internal resolution" } };
        Guid workspace;
        Guid document;
        JsonElement winner;
        string winningTitle;
        await using (var host = fixture.OpenHost())
        {
            workspace = await Activate(host, Example("issue-tracker"));
            using var editor = host.As("lukas", "issue-editors");
            var list = DocumentsUrl(workspace);
            var creates = await Task.WhenAll(
                Write(editor, HttpMethod.Post, list, create, HttpStatusCode.Created, key),
                Write(editor, HttpMethod.Post, list, create, HttpStatusCode.Created, key));
            Assert.True(JsonElement.DeepEquals(creates[0], creates[1]));
            document = creates[0].GetProperty("documentId").GetGuid();
            var url = DocumentUrl(workspace, document);
            var patch = new { fields = new { title = "First save" }, expectedRevision = 1 };
            var response = await Write(editor, HttpMethod.Patch, url, patch, HttpStatusCode.OK, editKey);
            Assert.Equal(2, Revision(response));

            var candidates = new[] { "Competing save A", "Competing save B" };
            var results = await Task.WhenAll(Array.ConvertAll(candidates, title =>
                Send(editor, HttpMethod.Patch, url, new { fields = new { title }, expectedRevision = 2 })));
            try
            {
                var won = Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
                winner = await won.Content.ReadFromJsonAsync<JsonElement>();
                winningTitle = candidates[Array.IndexOf(results, won)];
                var lost = Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
                var error = await lost.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("stale_revision", String(error, "code"));
            }
            finally
            {
                foreach (var result in results) result.Dispose();
            }

            await Error(await Send(editor, HttpMethod.Patch, url,
                    new { fields = new { title = "Other input" }, expectedRevision = 1 }, editKey),
                HttpStatusCode.Conflict, "request_id_reused");
            await Error(await Send(editor, HttpMethod.Patch, url,
                    new { fields = new { title = "First save" }, expectedRevision = 2 }, editKey),
                HttpStatusCode.Conflict, "request_id_reused");
            using var otherEditor = host.As("mia", "issue-editors");
            var other = await Write(otherEditor, HttpMethod.Post, list, create, HttpStatusCode.Created, key);
            Assert.NotEqual(document, other.GetProperty("documentId").GetGuid());
            var secondWorkspace = await Activate(host, Example("issue-tracker"));
            var independent = await Write(editor, HttpMethod.Post, DocumentsUrl(secondWorkspace), create,
                HttpStatusCode.Created, key);
            Assert.NotEqual(document, independent.GetProperty("documentId").GetGuid());
        }

        await using var restarted = fixture.OpenHost();
        using var sameActor = restarted.As("lukas", "issue-editors");
        var reordered = new
            { typeId = "issue", fields = new { resolution = "Internal resolution", title = "Original" } };
        var original = await Write(sameActor, HttpMethod.Post, DocumentsUrl(workspace), reordered,
            HttpStatusCode.Created, key);
        Assert.Equal(document, original.GetProperty("documentId").GetGuid());
        Assert.Equal(1, Revision(original));
        var path = DocumentUrl(workspace, document);
        var replay = await Write(sameActor, HttpMethod.Patch, path,
            new { expectedRevision = 1, fields = new { title = "First save" } }, HttpStatusCode.OK, editKey);
        Assert.Equal(2, Revision(replay));
        using var reviewOnly = restarted.As("lukas", "issue-reviewers");
        var receipt = await Write(reviewOnly, HttpMethod.Post, DocumentsUrl(workspace), create, HttpStatusCode.Created,
            key);
        Assert.True(JsonElement.DeepEquals(original, receipt));
        Assert.False(receipt.TryGetProperty("fields", out _));
        await Error(await reviewOnly.GetAsync(path), HttpStatusCode.Forbidden);
        using var lostAccess = restarted.As("lukas", "unrelated");
        await Error(await Send(lostAccess, HttpMethod.Post, DocumentsUrl(workspace), create, key),
            HttpStatusCode.Forbidden);
        Assert.Equal(3, Revision(winner));
        using var observer = restarted.As("observer", "issue-editors");
        var persisted = await observer.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(winningTitle, String(persisted.GetProperty("fields"), "title"));
        Assert.Equal(3, Revision(persisted));
        Assert.Equal(3, (await observer.GetFromJsonAsync<JsonElement>(path + "/history")).GetArrayLength());
    }

    [Fact]
    public async Task HistoryFailureRollsBackTheEditAndItsReceipt()
    {
        await using var host = fixture.OpenHost();
        var workspace = await Activate(host, Example("issue-tracker"));
        using var editor = host.As("lukas", "issue-editors");
        var url = DocumentUrl(workspace, await CreateIssue(editor, workspace, "Before"));
        var key = Guid.NewGuid();
        var edit = new { expectedRevision = 1, fields = new { title = "After" } };
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var install = new NpgsqlCommand("""
                                                    CREATE FUNCTION reject_document_revision_for_test() RETURNS trigger LANGUAGE plpgsql AS $$
                                                    BEGIN
                                                        RAISE EXCEPTION 'injected history fault';
                                                    END;
                                                    $$;
                                                    CREATE CONSTRAINT TRIGGER reject_document_revision AFTER INSERT ON document_history
                                                        DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION reject_document_revision_for_test();
                                                    """, connection);
        await install.ExecuteNonQueryAsync();
        try
        {
            using var failed = await Send(editor, HttpMethod.Patch, url, edit, key);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            var current = await editor.GetFromJsonAsync<JsonElement>(url);
            Assert.Equal(1, Revision(current));
            Assert.Equal("Before", String(current.GetProperty("fields"), "title"));
            Assert.Single((await editor.GetFromJsonAsync<JsonElement>(url + "/history")).EnumerateArray());
        }
        finally
        {
            await using var remove = new NpgsqlCommand("""
                                                       DROP TRIGGER reject_document_revision ON document_history;
                                                       DROP FUNCTION reject_document_revision_for_test();
                                                       """, connection);
            await remove.ExecuteNonQueryAsync();
        }

        var committed = await Write(editor, HttpMethod.Patch, url, edit, HttpStatusCode.OK, key);
        Assert.Equal(2, Revision(committed));
        Assert.Equal(2, (await editor.GetFromJsonAsync<JsonElement>(url + "/history")).GetArrayLength());
    }

    private static JsonNode Example(string name)
    {
        return JsonNode.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", name + ".json")))!;
    }

    private static string DocumentsUrl(Guid workspace)
    {
        return $"/api/workspaces/{workspace}/documents";
    }

    private static string DocumentUrl(Guid workspace, Guid document)
    {
        return $"{DocumentsUrl(workspace)}/{document}";
    }

    private static string? String(JsonElement element, string name)
    {
        return element.GetProperty(name).GetString();
    }

    private static long Revision(JsonElement element)
    {
        return element.GetProperty("revision").GetInt64();
    }

    private static async Task<Guid> Activate(WorkspaceApiHost host, JsonNode definition,
        WorkflowReceiver? receiver = null)
    {
        using var creator = host.As("admin", "workspace-creators");
        var staged = await Write(creator, HttpMethod.Post, "/api/workspaces", definition, HttpStatusCode.Created);
        var workspaceId = staged.GetProperty("workspaceId").GetGuid();
        var proposalId = staged.GetProperty("proposalId").GetGuid();
        host.Bind(workspaceId, "issue-review", "issue-reporting", "inventory-service");
        if (receiver is not null)
        {
            var config = host.Services.GetRequiredService<IConfiguration>();
            var prefix = $"Destinations:{workspaceId}:";
            config[prefix + "issue-review:Endpoint"] = receiver.BaseAddress + "/check";
            config[prefix + "issue-review:ReceiverSubject"] = "purchasing";
            config[prefix + "issue-reporting:Endpoint"] = receiver.BaseAddress + "/notify";
        }

        await Write(creator, HttpMethod.Post, $"/api/workspaces/{workspaceId}/proposals/{proposalId}/apply",
            new { mappings = Array.Empty<object>() }, HttpStatusCode.OK);
        return workspaceId;
    }

    private static async Task<Guid> CreateIssue(HttpClient editor, Guid workspace, string title)
    {
        var result = await Write(editor, HttpMethod.Post, DocumentsUrl(workspace),
            new { typeId = "issue", fields = new { title } }, HttpStatusCode.Created);
        return result.GetProperty("documentId").GetGuid();
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, object body,
        Guid? key = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Content = JsonContent.Create(body);
        if (key.HasValue) request.Headers.Add("Idempotency-Key", key.Value.ToString());
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> Write(HttpClient client, HttpMethod method, string url, object body,
        HttpStatusCode expected, Guid? key = null)
    {
        using var response = method == HttpMethod.Post && url.Contains("/proposals/", StringComparison.Ordinal)
            && url.EndsWith("/apply", StringComparison.Ordinal)
            ? await client.ApplyReviewedAsync(url[..^"/apply".Length], body)
            : await Send(client, method, url, body, key);
        var content = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected,
            $"{method} {url}: expected {(int)expected}, got {(int)response.StatusCode}. {content}");
        return JsonSerializer.Deserialize<JsonElement>(content);
    }

    private static async Task Error(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(status == response.StatusCode,
                $"Expected {(int)status}, got {(int)response.StatusCode}. {body}");
            if (code is not null)
                Assert.Equal(code, String(JsonSerializer.Deserialize<JsonElement>(body), "code"));
        }
    }
}
