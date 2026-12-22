using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task StartupProvisioningKeepsLocalEditsAndExportsAPortableDefinition()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "application.json");
            var input = Example("issue-tracker");
            await File.WriteAllTextAsync(file, input.ToJsonString());
            var workspace = Guid.NewGuid();
            var api = $"/api/workspaces/{workspace}";
            Guid initial;
            JsonElement exported;
            await using (var host = BootWorkspace(workspace, file, "first"))
            {
                await using var replica = BootWorkspace(workspace, file, "first");
                static Task Start(WorkspaceApiHost instance) => Task.Run(() =>
                {
                    using var client = instance.CreateClient();
                });

                await Task.WhenAll(Start(host), Start(replica));
                using var admin = host.As("admin", "issue-admins");
                var active = await admin.GetFromJsonAsync<JsonElement>(api + "/definition");
                Assert.Equal(1, active.GetProperty("version").GetInt32());
                initial = (await admin.GetFromJsonAsync<JsonElement>(api + "/startup")).GetProperty("proposalId")
                    .GetGuid();
                var local = input.DeepClone();
                local["documentTypes"]!["issue"]!["fields"]!["title"]!["label"] = "Local subject";
                var edit = await StageMigration(admin, workspace, local);
                await Write(admin, HttpMethod.Post, ProposalPath(workspace, edit) + "/apply", new { },
                    HttpStatusCode.OK);
                exported = await admin.GetFromJsonAsync<JsonElement>(api + "/definition/export");
                Assert.True(JsonNode.DeepEquals(local, JsonNode.Parse(exported.GetRawText())));
                Assert.DoesNotContain("first.example.test", exported.GetRawText());
                Assert.DoesNotContain("secret-first", exported.GetRawText());
                using var editor = host.As("editor", "issue-editors");
                await Error(await editor.GetAsync(api + "/definition/export"), HttpStatusCode.Forbidden);
            }

            // Whitespace and property ordering do not change the input.
            var label = input["label"]!.GetValue<string>();
            input.AsObject().Remove("label");
            input["label"] = label;
            await File.WriteAllTextAsync(file, input.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            await using (var host = BootWorkspace(workspace, file, "first"))
            {
                using var admin = host.As("admin", "issue-admins");
                Assert.True(JsonElement.DeepEquals(exported,
                    await admin.GetFromJsonAsync<JsonElement>(api + "/definition/export")));
                Assert.Equal(initial,
                    (await admin.GetFromJsonAsync<JsonElement>(api + "/startup")).GetProperty("proposalId").GetGuid());
            }

            input["label"] = "Updated startup definition";
            await File.WriteAllTextAsync(file, input.ToJsonString());
            Guid pending;
            await using (var host = BootWorkspace(workspace, file, "first"))
            {
                using var admin = host.As("admin", "issue-admins");
                pending = (await admin.GetFromJsonAsync<JsonElement>(api + "/startup")).GetProperty("proposalId")
                    .GetGuid();
                Assert.NotEqual(initial, pending);
                var review = await admin.GetFromJsonAsync<JsonElement>(ProposalPath(workspace, pending));
                Assert.Equal("Updated startup definition", String(review.GetProperty("definition"), "label"));
                Assert.True(review.GetProperty("ready").GetBoolean());
                Assert.True(JsonElement.DeepEquals(exported,
                    await admin.GetFromJsonAsync<JsonElement>(api + "/definition/export")));
                using var auditor = host.As("auditor", "issue-audit-readers");
                var history = await auditor.GetFromJsonAsync<JsonElement>(api + "/history");
                var staged = Assert.Single(history.EnumerateArray(),
                    e => String(e, "action") == "startup_proposal_staged");
                Assert.Equal("startup-provisioning", String(staged, "actorSubject"));
                Assert.Equal(pending, staged.GetProperty("proposalId").GetGuid());
            }

            await using (var host = BootWorkspace(workspace, file, "first"))
            {
                using var admin = host.As("admin", "issue-admins");
                Assert.Equal(pending,
                    (await admin.GetFromJsonAsync<JsonElement>(api + "/startup")).GetProperty("proposalId").GetGuid());
            }

            await File.WriteAllTextAsync(file, exported.GetRawText());
            var separate = Guid.NewGuid();
            await using var imported = BootWorkspace(separate, file, "second");
            using var reader = imported.As("admin", "issue-admins");
            Assert.True(JsonElement.DeepEquals(exported,
                await reader.GetFromJsonAsync<JsonElement>($"/api/workspaces/{separate}/definition/export")));
            await using var scope = imported.Services.CreateAsyncScope();
            var binding = await scope.ServiceProvider.GetRequiredService<IDeliveryDestinations>()
                .ResolveAsync(separate, "issue-review", default);
            Assert.Equal("second.example.test", binding!.Endpoint.Host);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task StartupProvisioningMissingBindingsRollsBackFirstActivation()
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, Example("issue-tracker").ToJsonString());
            var workspace = Guid.NewGuid();
            await using var failed = BootWorkspace(workspace, file, "missing");
            failed.StartupSettings.Remove($"Destinations:{workspace}:issue-review:Endpoint");
            Assert.ThrowsAny<Exception>(() => failed.CreateClient());
            await using var check = new NpgsqlConnection(fixture.ConnectionString);
            await check.OpenAsync();
            await using var query = new NpgsqlCommand("""
                                                      SELECT (SELECT count(*) FROM workspaces WHERE id=$1)
                                                           + (SELECT count(*) FROM startup_inputs WHERE workspace_id=$1)
                                                           + (SELECT count(*) FROM definition_proposals WHERE workspace_id=$1)
                                                           + (SELECT count(*) FROM workspace_history WHERE workspace_id=$1)
                                                      """, check);
            query.Parameters.AddWithValue(workspace);
            Assert.Equal(0L, (long)(await query.ExecuteScalarAsync())!);
            await using var retry = BootWorkspace(workspace, file, "fixed");
            using var admin = retry.As("admin", "issue-admins");
            Assert.Equal(1,
                (await admin.GetFromJsonAsync<JsonElement>($"/api/workspaces/{workspace}/definition"))
                .GetProperty("version").GetInt32());
        }
        finally
        {
            File.Delete(file);
        }
    }

    private WorkspaceApiHost BootWorkspace(Guid workspace, string file, string environment)
    {
        var host = fixture.OpenHost(false);
        host.StartupSettings[$"StartupProvisioning:Workspaces:{workspace}:DefinitionFile"] = file;
        foreach (var name in new[] { "issue-review", "issue-reporting" })
        {
            host.StartupSettings[$"Destinations:{workspace}:{name}:Endpoint"] =
                $"https://{environment}.example.test/{name}";
            host.StartupSettings[$"Destinations:{workspace}:{name}:BearerToken"] = $"secret-{environment}";
        }

        return host;
    }
}
