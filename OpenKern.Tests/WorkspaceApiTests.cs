using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace OpenKern.Tests;

public sealed class WorkspaceApiTests(WorkspaceApiFixture fixture) : IClassFixture<WorkspaceApiFixture>
{
    [Fact]
    public async Task BothExamplesCanBeStagedPreviewedActivatedAndReadAfterRestart()
    {
        var issues = Example("issue-tracker");
        var inventory = Example("inventory");
        StagedWorkspace issueWorkspace;
        StagedWorkspace inventoryWorkspace;

        await using (var host = fixture.OpenHost())
        {
            using var creator = host.As("lukas", "workspace-creators");
            issueWorkspace = await Stage(creator, issues);
            inventoryWorkspace = await Stage(creator, inventory);
            Assert.NotEqual(issueWorkspace.Id, inventoryWorkspace.Id);

            using var inactive = await creator.GetAsync(issueWorkspace.DefinitionPath);
            var problem = await Problem(inactive, HttpStatusCode.Conflict);
            Assert.Equal("definition_inactive", problem.GetProperty("code").GetString());
            using var differentCreator = host.As("another-creator", "workspace-creators");
            using var denied = await differentCreator.GetAsync(issueWorkspace.ProposalPath);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var mispaired =
                await creator.GetAsync(
                    $"/api/workspaces/{issueWorkspace.Id}/proposals/{inventoryWorkspace.ProposalId}");
            Assert.Equal(HttpStatusCode.NotFound, mispaired.StatusCode);
            using var lostCreationRight = host.As("lukas", "issue-admins");
            using var deniedApply = await lostCreationRight.PostAsJsonAsync(issueWorkspace.ProposalPath + "/apply", new { });
            Assert.Equal(HttpStatusCode.Forbidden, deniedApply.StatusCode);
            var mapped = new { mappings = new[] { new { from = "inReview", to = "awaitingApproval" } } };
            using var deniedMapping =
                await lostCreationRight.PostAsJsonAsync(issueWorkspace.ProposalPath + "/apply", mapped);
            Assert.Equal(HttpStatusCode.Forbidden, deniedMapping.StatusCode);
            using var invalidMapping = await creator.ApplyReviewedAsync(issueWorkspace.ProposalPath, mapped);
            await Problem(invalidMapping, HttpStatusCode.UnprocessableEntity);

            host.Bind(issueWorkspace.Id, "issue-reporting");
            await Preview(creator, issueWorkspace, issues, "issue-review");
            using var blocked = await Apply(creator, issueWorkspace);
            await Problem(blocked, HttpStatusCode.Conflict);

            host.Bind(issueWorkspace.Id, "issue-review");
            await Preview(creator, issueWorkspace, issues);
            await Activate(creator, issueWorkspace);

            await Preview(creator, inventoryWorkspace, inventory, "inventory-service");
            host.Bind(inventoryWorkspace.Id, "inventory-service");
            await Preview(creator, inventoryWorkspace, inventory);
            await Activate(creator, inventoryWorkspace);
        }

        await using var restarted = fixture.OpenHost();
        using var issueReviewer = restarted.As("reviewer", "issue-reviewers");
        using var inventoryAdmin = restarted.As("inventory-user", "inventory-admins");
        using var creatorAfterActivation = restarted.As("lukas", "workspace-creators");
        await ReadVersionOne(issueReviewer, issueWorkspace, issues);
        await ReadVersionOne(inventoryAdmin, inventoryWorkspace, inventory);
        using var wrongWorkspace = await issueReviewer.GetAsync(inventoryWorkspace.DefinitionPath);
        Assert.Equal(HttpStatusCode.Forbidden, wrongWorkspace.StatusCode);
        using var noLongerBootstrap = await creatorAfterActivation.GetAsync(issueWorkspace.DefinitionPath);
        Assert.Equal(HttpStatusCode.Forbidden, noLongerBootstrap.StatusCode);
        using var reviewerApply = await Apply(issueReviewer, issueWorkspace);
        Assert.Equal(HttpStatusCode.Forbidden, reviewerApply.StatusCode);
    }

    [Fact]
    public async Task WorkspaceOpenApiRequiresDefinitionAccessAndFollowsActivation()
    {
        await using var host = fixture.OpenHost();
        using var admin = host.As("admin", "workspace-creators", "issue-admins");
        var definition = Example("issue-tracker");
        var workspace = await Stage(admin, definition);
        var path = $"/api/workspaces/{workspace.Id}/openapi.json";
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        await Problem(await admin.GetAsync(path), HttpStatusCode.Conflict);
        host.Bind(workspace.Id, "issue-review", "issue-reporting");
        await Activate(admin, workspace);
        using var editor = host.As("editor", "issue-editors");
        await Problem(await editor.GetAsync(path), HttpStatusCode.Forbidden);

        var revised = JsonNode.Parse(definition.GetRawText())!;
        revised["documentTypes"]!["issue"]!["fields"]!["priority"] = JsonNode.Parse("""
            {"type":"quantity","label":"Priority"}
            """);
        using var proposal = await admin.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/proposals", revised);
        Assert.Equal(HttpStatusCode.Created, proposal.StatusCode);
        using var reader = host.As("consumer", "issue-reviewers");
        using var before = await reader.GetAsync(path);
        before.EnsureSuccessStatusCode();
        Assert.True(before.Headers.CacheControl?.NoStore);
        var snapshot = await before.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("1", (string?)snapshot!["info"]!["version"]);
        Assert.Null(Fields(snapshot)["priority"]);

        var staged = await proposal.Content.ReadFromJsonAsync<JsonElement>();
        var next = new StagedWorkspace(workspace.Id, staged.GetProperty("proposalId").GetGuid());
        using var applied = await Apply(admin, next);
        applied.EnsureSuccessStatusCode();
        var updated = await reader.GetFromJsonAsync<JsonObject>(path);
        Assert.Equal("2", (string?)updated!["info"]!["version"]);
        Assert.Equal("number", (string?)Fields(updated)["priority"]!["type"]);

        static JsonNode Fields(JsonObject spec) =>
            spec["components"]!["schemas"]!["DocumentView.issue"]!["properties"]!["fields"]!["properties"]!;
    }

    [Theory]
    [InlineData("https://different-issuer.example.test", WorkspaceApiHost.Audience)]
    [InlineData(WorkspaceApiHost.Issuer, "different-audience")]
    public async Task TokenFromWrongIssuerOrForAnotherAudienceIsRejected(string issuer, string audience)
    {
        await using var host = fixture.OpenHost();
        using var client = host.WithToken("creator", ["workspace-creators"], issuer, audience);
        using var response = await client.PostAsJsonAsync("/api/workspaces", Example("issue-tracker"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("invalid\0subject")]
    public async Task WorkspaceRequiresAStorableActorIdentity(string subject)
    {
        await using var host = fixture.OpenHost();
        using var client = host.As(subject, "workspace-creators");
        using var response = await client.PostAsJsonAsync("/api/workspaces", Example("issue-tracker"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ActivationRequiresAnAdminClaimMappingEvenWhenAllDestinationsAreBound()
    {
        var definition = JsonNode.Parse(Example("issue-tracker").GetRawText())!;
        definition["claimMappings"] = new JsonArray();
        await using var host = fixture.OpenHost();
        using var creator = host.As("lukas", "workspace-creators");
        var workspace = await Stage(creator, JsonSerializer.SerializeToElement(definition));
        host.Bind(workspace.Id, "issue-review", "issue-reporting");
        var preview = await creator.GetFromJsonAsync<JsonElement>(workspace.ProposalPath);
        Assert.False(preview.GetProperty("ready").GetBoolean());
        Assert.False(preview.GetProperty("hasAdminMapping").GetBoolean());
        Assert.Empty(preview.GetProperty("missingDestinations").EnumerateArray());
        using var blocked = await Apply(creator, workspace);
        await Problem(blocked, HttpStatusCode.Conflict);
        using var inactive = await creator.GetAsync(workspace.DefinitionPath);
        var problem = await Problem(inactive, HttpStatusCode.Conflict);
        Assert.Equal("definition_inactive", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task OnlyTheAuthorizedCreatorCanCorrectTheInitialProposalInPlace()
    {
        await using var host = fixture.OpenHost();
        using var lukas = host.As("lukas", "workspace-creators", "inventory-admins");
        var valid = Example("inventory");
        var incomplete = JsonNode.Parse(valid.GetRawText())!;
        incomplete["claimMappings"] = new JsonArray();
        var staged = await Stage(lukas, JsonSerializer.SerializeToElement(incomplete));
        host.Bind(staged.Id, "inventory-service");
        using var other = host.As("anna", "workspace-creators");
        using var revoked = host.As("lukas", "inventory-admins");
        foreach (var actor in new[] { other, revoked })
        {
            using var denied = await actor.PutAsJsonAsync(staged.ProposalPath, valid);
            await Problem(denied, HttpStatusCode.Forbidden);
        }

        using var unreviewed = await lukas.PutAsJsonAsync(staged.ProposalPath, valid);
        await Problem(unreviewed, HttpStatusCode.PreconditionRequired);
        using var invalid = await lukas.PutReviewedAsync(staged.ProposalPath, new { label = "Invalid" });
        await Problem(invalid, HttpStatusCode.UnprocessableEntity);
        var before = await lukas.GetFromJsonAsync<JsonElement>(staged.ProposalPath);
        Assert.False(before.GetProperty("ready").GetBoolean());
        Assert.True(JsonElement.DeepEquals(before.GetProperty("definition"),
            JsonSerializer.SerializeToElement(incomplete)));
        using var replaced = await lukas.PutReviewedAsync(staged.ProposalPath, valid);
        replaced.EnsureSuccessStatusCode();
        var receipt = await replaced.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(staged.Id, receipt.GetProperty("workspaceId").GetGuid());
        Assert.Equal(staged.ProposalId, receipt.GetProperty("proposalId").GetGuid());
        Assert.Equal(JsonValueKind.Null, receipt.GetProperty("baseVersion").ValueKind);
        await Preview(lukas, staged, valid);
        using var unreviewedApply = await lukas.PostAsJsonAsync(staged.ProposalPath + "/apply", new { });
        await Problem(unreviewedApply, HttpStatusCode.PreconditionRequired);
        await Activate(lukas, staged);
        var applied = await lukas.GetFromJsonAsync<JsonElement>(staged.ProposalPath);
        Assert.Equal(1, applied.GetProperty("appliedVersion").GetInt32());
        using var stale = await lukas.PutReviewedAsync(staged.ProposalPath, valid);
        await Problem(stale, HttpStatusCode.Conflict);
        await ReadVersionOne(lukas, staged, valid);
    }

    [Fact]
    public async Task OneClaimCanSupplyAdminRightsThroughTwoRoles()
    {
        var definition = JsonNode.Parse(Example("issue-tracker").GetRawText())!;
        var roles = definition["roles"]!;
        roles["admin"]!["workspaceActions"] = new JsonArray("manageRoles", "readDefinition");
        roles["assigner"] = new JsonObject { ["workspaceActions"] = new JsonArray("assignRoles") };
        definition["claimMappings"]!.AsArray().Add(new JsonObject
        {
            ["claim"] = "groups", ["value"] = "issue-admins", ["role"] = "assigner"
        });

        await using var host = fixture.OpenHost();
        using var creator = host.As("lukas", "workspace-creators", "issue-admins");
        var candidate = JsonSerializer.SerializeToElement(definition);
        var workspace = await Stage(creator, candidate);
        host.Bind(workspace.Id, "issue-review", "issue-reporting");
        await Preview(creator, workspace, candidate);
        await Activate(creator, workspace);
        await ReadVersionOne(creator, workspace, candidate);
    }

    [Fact]
    public async Task InvalidOrUnauthorizedImportsLeaveNeitherWorkspaceNorProposal()
    {
        await using var host = fixture.OpenHost();
        var before = await CreationCounts();
        var example = Example("issue-tracker");
        using var anonymous = host.CreateClient();
        using var unauthenticated = await anonymous.PostAsJsonAsync("/api/workspaces", example);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        using var reviewer = host.As("reviewer", "issue-reviewers");
        using var unauthorized = await reviewer.PostAsJsonAsync("/api/workspaces", example);
        Assert.Equal(HttpStatusCode.Forbidden, unauthorized.StatusCode);

        using var creator = host.As("creator", "workspace-creators");
        using var invalidJson = new StringContent("{", Encoding.UTF8, "application/json");
        using var malformed = await creator.PostAsync("/api/workspaces", invalidJson);
        await Problem(malformed, HttpStatusCode.BadRequest);
        using var schemaError = await creator.PostAsJsonAsync("/api/workspaces", new { label = "No types" });
        await Problem(schemaError, HttpStatusCode.UnprocessableEntity);

        var invalid = JsonNode.Parse(example.GetRawText())!;
        invalid["documentTypes"]!["issue"]!["workflow"]!["transitions"]!["close"]!["to"] = "missing";
        using var semanticError = await creator.PostAsJsonAsync("/api/workspaces", invalid);
        var problem = await Problem(semanticError, HttpStatusCode.UnprocessableEntity);
        Assert.Contains(problem.GetProperty("errors").EnumerateArray(), item =>
            item.GetProperty("code").GetString() == "unknown_reference" &&
            item.GetProperty("path").GetString() == "/documentTypes/issue/workflow/transitions/close/to");
        Assert.Equal(before, await CreationCounts());
    }

    [Fact]
    public async Task FailureAtDatabaseCommitRollsBackVersionPointerAuditAndProposalState()
    {
        await using var host = fixture.OpenHost();
        using var client = host.As("creator", "workspace-creators", "issue-admins");
        var definition = Example("issue-tracker");
        var workspace = await Stage(client, definition);
        host.Bind(workspace.Id, "issue-review", "issue-reporting");
        var before = await ActivationCounts(workspace.Id);
        await using var observer = await OpenConnection();
        await using var injectFault = new NpgsqlCommand("""
                                                        CREATE FUNCTION reject_activation_for_test() RETURNS trigger LANGUAGE plpgsql AS $$
                                                        BEGIN
                                                            RAISE EXCEPTION 'injected activation commit failure';
                                                        END;
                                                        $$;
                                                        CREATE CONSTRAINT TRIGGER reject_activation
                                                            AFTER INSERT ON workspace_history DEFERRABLE INITIALLY DEFERRED
                                                            FOR EACH ROW EXECUTE FUNCTION reject_activation_for_test();
                                                        """, observer);
        await injectFault.ExecuteNonQueryAsync();
        try
        {
            using var failed = await Apply(client, workspace);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.Equal(before, await ActivationCounts(workspace.Id));
            using var inactive = await client.GetAsync(workspace.DefinitionPath);
            Assert.Equal(HttpStatusCode.Conflict, inactive.StatusCode);
            await Preview(client, workspace, definition);
        }
        finally
        {
            await using var removeFault = new NpgsqlCommand("""
                                                            DROP TRIGGER reject_activation ON workspace_history;
                                                            DROP FUNCTION reject_activation_for_test();
                                                            """, observer);
            await removeFault.ExecuteNonQueryAsync();
        }

        await Activate(client, workspace);
        await ReadVersionOne(client, workspace, definition);
    }

    [Fact]
    public async Task ConcurrentActivationCommitsVersionOneAndItsAuditOnce()
    {
        await using var host = fixture.OpenHost();
        using var client = host.As("creator", "workspace-creators", "inventory-admins");
        var definition = Example("inventory");
        var workspace = await Stage(client, definition);
        host.Bind(workspace.Id, "inventory-service");
        var before = await ActivationCounts(workspace.Id);
        var preview = await client.GetFromJsonAsync<JsonElement>(workspace.ProposalPath);
        var revision = preview.GetProperty("revision").GetString()!;
        var apply = client.ApplyReviewedAsync(workspace.ProposalPath, revision: revision);
        using var second = await client.ApplyReviewedAsync(workspace.ProposalPath, revision: revision);
        using var first = await apply;
        var statuses = new[] { first.StatusCode, second.StatusCode };
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.PreconditionFailed }, statuses.Order().ToArray());
        var after = await ActivationCounts(workspace.Id);
        Assert.Equal((1L, 1L, before.Audit + 1, 1L), after);
        await ReadVersionOne(client, workspace, definition);
    }

    private static JsonElement Example(string name)
    {
        return JsonSerializer.Deserialize<JsonElement>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", name + ".json")));
    }

    private static async Task<StagedWorkspace> Stage(HttpClient client, JsonElement definition)
    {
        using var response = await client.PostAsJsonAsync("/api/workspaces", definition);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        var workspace = new StagedWorkspace(result.GetProperty("workspaceId").GetGuid(),
            result.GetProperty("proposalId").GetGuid());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("activeVersion").ValueKind);
        Assert.Equal(workspace.ProposalPath, new Uri(client.BaseAddress!, response.Headers.Location!).AbsolutePath);
        return workspace;
    }

    private static async Task Preview(HttpClient client, StagedWorkspace workspace, JsonElement expected,
        params string[] missing)
    {
        var result = await client.GetFromJsonAsync<JsonElement>(workspace.ProposalPath);
        Assert.Equal(workspace.ProposalId, result.GetProperty("proposalId").GetGuid());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("baseVersion").ValueKind);
        Assert.True(result.GetProperty("hasAdminMapping").GetBoolean());
        Assert.Equal(missing.Length == 0, result.GetProperty("ready").GetBoolean());
        Assert.Equal(missing, result.GetProperty("missingDestinations").Deserialize<string[]>());
        Assert.True(JsonElement.DeepEquals(expected, result.GetProperty("definition")));
    }

    private static Task<HttpResponseMessage> Apply(HttpClient client, StagedWorkspace workspace)
    {
        return client.ApplyReviewedAsync(workspace.ProposalPath, new { mappings = Array.Empty<object>() });
    }

    private static async Task Activate(HttpClient client, StagedWorkspace workspace)
    {
        using var applied = await Apply(client, workspace);
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        var result = await applied.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(workspace.Id, result.GetProperty("workspaceId").GetGuid());
        Assert.Equal(1, result.GetProperty("activeVersion").GetInt32());
    }

    private static async Task ReadVersionOne(HttpClient client, StagedWorkspace workspace, JsonElement expected)
    {
        var result = await client.GetFromJsonAsync<JsonElement>(workspace.DefinitionPath);
        Assert.Equal(1, result.GetProperty("version").GetInt32());
        Assert.True(JsonElement.DeepEquals(expected, result.GetProperty("definition")));
    }

    private static async Task<JsonElement> Problem(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((int)status, result.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(result.GetProperty("traceId").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(result.GetProperty("code").GetString()));
        return result;
    }

    private async Task<NpgsqlConnection> OpenConnection()
    {
        var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private async Task<(long Workspaces, long Proposals)> CreationCounts()
    {
        await using var connection = await OpenConnection();
        await using var query = new NpgsqlCommand("""
                                                  SELECT (SELECT COUNT(*) FROM workspaces), (SELECT COUNT(*) FROM definition_proposals)
                                                  """, connection);
        await using var reader = await query.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    private async Task<(long Versions, long Pointers, long Audit, long AppliedProposals)> ActivationCounts(
        Guid workspace)
    {
        await using var connection = await OpenConnection();
        await using var query = new NpgsqlCommand("""
                                                  SELECT (SELECT COUNT(*) FROM definition_versions WHERE workspace_id = $1),
                                                         (SELECT COUNT(*) FROM active_definitions WHERE workspace_id = $1 AND version IS NOT NULL),
                                                         (SELECT COUNT(*) FROM workspace_history WHERE workspace_id = $1),
                                                         (SELECT COUNT(*) FROM definition_proposals WHERE workspace_id = $1 AND applied_version IS NOT NULL)
                                                  """, connection);
        query.Parameters.Add(new NpgsqlParameter { Value = workspace });
        await using var reader = await query.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3));
    }

    private sealed record StagedWorkspace(Guid Id, Guid ProposalId)
    {
        public string DefinitionPath => $"/api/workspaces/{Id}/definition";
        public string ProposalPath => $"/api/workspaces/{Id}/proposals/{ProposalId}";
    }
}
