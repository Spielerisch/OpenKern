using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlazorBlueprint.Components;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.Components;
using OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task EquipmentCopyShowsTheMissingEditPermissionUntilTheLiveRoleCanApplyIt()
    {
        await using var host = fixture.OpenHost(false);
        var live = Example("issue-tracker");
        live["documentTypes"]!["equipment"] = JsonNode.Parse("""
            {"label":"Equipment","numberPrefix":"EQ-","fields":{"name":{"type":"text","label":"Name","required":true}}}
            """);
        live["roles"]!["admin"]!["documents"] = JsonNode.Parse("""{"equipment":{"actions":["create","read"]}}""");
        var workspace = await Activate(host, live);
        using var coordinator = host.As("anna", "issue-admins");
        var first = await CreateDocument(coordinator, workspace, "equipment", new { name = "Drill A" });
        var second = await CreateDocument(coordinator, workspace, "equipment", new { name = "Drill B" });
        var candidate = live.DeepClone();
        candidate["documentTypes"]!["equipment"]!["fields"]!["newque"] =
            JsonNode.Parse("""{"type":"text","label":"newque","required":true}""");
        var id = await StageMigration(coordinator, workspace, candidate);
        using var client = host.As("anna", "issue-admins");
        client.BaseAddress = new Uri(client.BaseAddress!, "api/");
        var api = new InitialProposalClient(client);
        var before = await api.PreviewAsync(workspace, id, default);
        await api.BackfillAsync(workspace, before, new FieldBackfill("equipment", "newque") { SourceFieldId = "name" }, default);
        var denied = await api.PreviewAsync(workspace, id, default);
        Assert.False(denied.Ready);
        Assert.False(denied.CanApply);
        Assert.Equal(2, denied.Diagnostics.Count);
        Assert.All(denied.Diagnostics, d => Assert.True(d.EditPermissionRequired));
        Assert.Equal("Drill A", denied.Diagnostics.Single(d => d.DocumentId == first).ProposedValue!.Value.GetString());
        Assert.Equal("Drill B", denied.Diagnostics.Single(d => d.DocumentId == second).ProposedValue!.Value.GetString());
        var markup = await RenderBackfillEditor(live.AsObject(), workspace, denied, api);
        Assert.Contains("Equipment", markup);
        Assert.Contains("Your account needs edit access to this field", markup);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => api.ApplyAsync(workspace, denied, default));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.Equal("backfill_access_denied", error.Data["code"]);
        Assert.IsType<string>(error.Data["traceId"]);
        Assert.Equal(1, Revision(await coordinator.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, first))));

        live["roles"]!["admin"]!["documents"]!["equipment"]!["actions"]!.AsArray().Add("edit");
        var grant = await StageMigration(coordinator, workspace, live);
        await Write(coordinator, HttpMethod.Post, ProposalPath(workspace, grant) + "/apply", new { }, HttpStatusCode.OK);
        var allowed = await api.PreviewAsync(workspace, id, default);
        Assert.True(allowed.Ready);
        Assert.True(allowed.CanApply);
        Assert.All(allowed.Diagnostics, d => Assert.False(d.EditPermissionRequired));
        await api.ApplyAsync(workspace, allowed, default);
        foreach (var (doc, expected) in new[] { (first, "Drill A"), (second, "Drill B") })
        {
            var record = await coordinator.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, doc));
            Assert.Equal(expected, String(record.GetProperty("fields"), "newque"));
            Assert.Equal(2, Revision(record));
        }
    }

    [Fact]
    public async Task BackfillEditConditionOnAHiddenFieldOnlyChangesOverallReadiness()
    {
        await using var host = fixture.OpenHost(false);
        var live = Example("issue-tracker");
        var issue = live["documentTypes"]!["issue"]!;
        issue["fields"]!["gate"] = JsonNode.Parse("""{"type":"text","label":"Gate","readRoles":["editor"]}""");
        issue["conditions"]!["canCopy"] = JsonNode.Parse("""{"label":"Allow copy","field":"gate","operator":"equals","value":"open"}""");
        live["roles"]!["receiver"]!["documents"]!["issue"]!["actions"]!.AsArray().Add("edit");
        var workspace = await Activate(host, live);
        using var owner = host.As("steward", "issue-admins", "issue-editors");
        using var limited = host.As("operator", "issue-admins", "issue-services");
        var record = await CreateDocument(owner, workspace, "issue", new { title = "Visible value", gate = "open" });
        issue["fields"]!["newTitle"] = JsonNode.Parse("""{"type":"text","label":"New title","required":true,"editWhen":"canCopy"}""");
        var id = await StageMigration(owner, workspace, live);
        var path = ProposalPath(workspace, id);
        using var saved = await owner.PutAsJsonAsync(path + "/backfills", new { typeId = "issue", fieldId = "newTitle", sourceFieldId = "title" });
        saved.EnsureSuccessStatusCode();
        var allowed = await limited.GetFromJsonAsync<JsonObject>(path);
        Assert.True(allowed!["ready"]!.GetValue<bool>());
        await Write(owner, HttpMethod.Patch, DocumentUrl(workspace, record), new { fields = new { gate = "closed" } }, HttpStatusCode.OK);
        var blocked = await limited.GetFromJsonAsync<JsonObject>(path);
        Assert.False(blocked!["ready"]!.GetValue<bool>());
        blocked["ready"] = true;
        Assert.True(JsonNode.DeepEquals(allowed, blocked));
        await Error(await limited.PostAsJsonAsync(path + "/apply", new { }), HttpStatusCode.Forbidden, "backfill_access_denied");
        var visible = await owner.GetFromJsonAsync<JsonElement>(path);
        Assert.True(Assert.Single(Diagnostics(visible)).GetProperty("editPermissionRequired").GetBoolean());
    }

    [Fact]
    public async Task CopyBackfillPreviewsAuthorizedDatesAndCopiesTheCurrentValueBeforeRetirement()
    {
        await using var host = fixture.OpenHost(false);
        var original = Example("issue-tracker");
        var fields = original["documentTypes"]!["issue"]!["fields"]!.AsObject();
        fields["scheduled"] = JsonNode.Parse("""{"type":"date","label":"Scheduled","readRoles":["editor"]}""");
        original["roles"]!["receiver"]!["documents"]!["issue"]!["actions"]!.AsArray().Add("edit");
        var workspace = await Activate(host, original);
        using var owner = host.As("steward", "issue-admins", "issue-editors");
        using var restricted = host.As("reviewer", "issue-admins", "issue-services");
        var first = await CreateDocument(owner, workspace, "issue", new { title = "First", scheduled = "2026-03-15" });
        var second = await CreateDocument(owner, workspace, "issue", new { title = "Second", scheduled = "2026-04-17" });
        var empty = await CreateIssue(owner, workspace, "No date yet");
        var candidate = original.DeepClone();
        var next = candidate["documentTypes"]!["issue"]!["fields"]!.AsObject();
        next.Remove("scheduled");
        next["due"] = JsonNode.Parse("""{"type":"date","label":"Due date","required":true}""");
        var id = await StageMigration(owner, workspace, candidate);
        var path = ProposalPath(workspace, id);

        using var client = host.As("steward", "issue-admins", "issue-editors");
        client.BaseAddress = new Uri(client.BaseAddress!, "api/");
        var api = new InitialProposalClient(client);
        var preview = await api.PreviewAsync(workspace, id, default);
        var initial = await RenderBackfillEditor(original.AsObject(), workspace, preview, api);
        Assert.Contains("Blocking fields", initial);
        Assert.Contains("Fill missing values", initial);
        Assert.True(initial.IndexOf("Blocking fields", StringComparison.Ordinal) < initial.IndexOf("Fill missing values", StringComparison.Ordinal));
        Assert.Contains("type=\"date\"", initial);
        Assert.Contains("Copy from another field", initial);
        await api.BackfillAsync(workspace, preview, new FieldBackfill("issue", "due") { SourceFieldId = "scheduled" }, default);

        var copied = await api.PreviewAsync(workspace, id, default);
        Assert.False(copied.Ready);
        Assert.Equal("scheduled", Assert.Single(copied.Backfills).SourceFieldId);
        Assert.Equal("2026-03-15", copied.Diagnostics.Single(d => d.DocumentId == first).ProposedValue!.Value.GetString());
        Assert.Equal("2026-04-17", copied.Diagnostics.Single(d => d.DocumentId == second).ProposedValue!.Value.GetString());
        Assert.Contains(copied.Diagnostics, d => d.DocumentId == empty && d.Code == "required_field");
        Assert.Contains("Scheduled", await RenderBackfillEditor(original.AsObject(), workspace, copied, api));
        var limited = await restricted.GetFromJsonAsync<JsonElement>(path);
        Assert.Empty(Diagnostics(limited));
        Assert.DoesNotContain("2026-03-15", limited.GetRawText());
        Assert.DoesNotContain(first.ToString(), limited.GetRawText());
        await Error(await restricted.PostAsJsonAsync(path + "/apply", new { }), HttpStatusCode.Forbidden);
        await BlockedProblem(owner, path);

        await Write(owner, HttpMethod.Patch, DocumentUrl(workspace, empty), new { fields = new { scheduled = "2026-06-02" } }, HttpStatusCode.OK);
        var ready = await api.PreviewAsync(workspace, id, default);
        Assert.True(ready.Ready);
        var hiddenSource = await restricted.GetFromJsonAsync<JsonElement>(path);
        Assert.False(hiddenSource.GetProperty("ready").GetBoolean());
        Assert.True(hiddenSource.GetProperty("canApply").GetBoolean());
        Assert.Empty(Diagnostics(hiddenSource));
        await Write(owner, HttpMethod.Patch, DocumentUrl(workspace, first), new { fields = new { scheduled = "2026-05-01" } }, HttpStatusCode.OK);
        await api.ApplyAsync(workspace, ready, default);
        foreach (var (doc, date) in new[] { (first, "2026-05-01"), (second, "2026-04-17"), (empty, "2026-06-02") })
        {
            var values = (await owner.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, doc))).GetProperty("fields");
            Assert.Equal(date, String(values, "due"));
            Assert.False(values.TryGetProperty("scheduled", out _));
        }
    }

    [Fact]
    public async Task CopyBackfillPreservesPopulatedDestinationsAndCopiesZero()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var fields = definition["documentTypes"]!["issue"]!["fields"]!.AsObject();
        fields["estimate"] = JsonNode.Parse("""{"type":"quantity","label":"Estimate"}""");
        fields["remaining"] = JsonNode.Parse("""{"type":"quantity","label":"Remaining"}""");
        var workspace = await Activate(host, definition);
        using var owner = host.As("steward", "issue-admins", "issue-editors");
        var zero = await CreateDocument(owner, workspace, "issue", new { title = "No work left", estimate = 0 });
        var existing = await CreateDocument(owner, workspace, "issue", new { title = "Already set", estimate = 7, remaining = 3 });
        fields["remaining"]!["required"] = true;
        var path = ProposalPath(workspace, await StageMigration(owner, workspace, definition));
        using var saved = await owner.PutAsJsonAsync(path + "/backfills",
            new { typeId = "issue", fieldId = "remaining", sourceFieldId = "estimate" });
        saved.EnsureSuccessStatusCode();
        var preview = await owner.GetFromJsonAsync<JsonElement>(path);
        var change = Assert.Single(Diagnostics(preview));
        Assert.Equal(zero, change.GetProperty("documentId").GetGuid());
        Assert.Equal(0, change.GetProperty("proposedValue").GetInt32());
        await Write(owner, HttpMethod.Post, path + "/apply", new { }, HttpStatusCode.OK);
        var preserved = await owner.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, existing));
        Assert.Equal(1, Revision(preserved));
        Assert.Equal(3, preserved.GetProperty("fields").GetProperty("remaining").GetInt32());
        var copied = await owner.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, zero));
        Assert.Equal(0, copied.GetProperty("fields").GetProperty("remaining").GetInt32());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OptionalCopyBackfillRechecksReferenceValuesAndLeavesEmptySourcesAlone(bool multiple)
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var fields = definition["documentTypes"]!["issue"]!["fields"]!.AsObject();
        fields["oldLink"] = new JsonObject { ["label"] = "Old link", ["type"] = "reference", ["targetType"] = "project", ["multiple"] = multiple };
        var workspace = await Activate(host, definition);
        using var owner = host.As("steward", "issue-admins", "issue-editors");
        var target = await CreateDocument(owner, workspace, "project", new { name = "First target" });
        var second = await CreateDocument(owner, workspace, "project", new { name = "Other target" });
        object Link(Guid id) => multiple ? new[] { id } : id;
        var issue = await CreateDocument(owner, workspace, "issue", new { title = "Linked", oldLink = Link(target) });
        var missing = await CreateIssue(owner, workspace, "Unlinked");
        fields["newLink"] = fields["oldLink"]!.DeepClone();
        var path = ProposalPath(workspace, await StageMigration(owner, workspace, definition));
        await Error(await owner.PutAsJsonAsync(path + "/backfills", new { typeId = "issue", fieldId = "newLink", sourceFieldId = "title" }), HttpStatusCode.UnprocessableEntity);
        await Error(await owner.PutAsJsonAsync(path + "/backfills", new { typeId = "issue", fieldId = "newLink", sourceFieldId = "oldLink", value = Link(target) }), HttpStatusCode.UnprocessableEntity);
        using var saved = await owner.PutAsJsonAsync(path + "/backfills", new { typeId = "issue", fieldId = "newLink", sourceFieldId = "oldLink" });
        saved.EnsureSuccessStatusCode();
        var preview = await owner.GetFromJsonAsync<JsonElement>(path);
        Assert.True(preview.GetProperty("ready").GetBoolean());
        Assert.Equal(issue, Assert.Single(Diagnostics(preview)).GetProperty("documentId").GetGuid());
        await Write(owner, HttpMethod.Post, DocumentUrl(workspace, target) + "/archive", new { expectedRevision = 1 }, HttpStatusCode.OK);
        var blocked = await BlockedProblem(owner, path);
        Assert.Contains(Diagnostics(blocked), d => String(d, "code") == "invalid_reference");
        await Write(owner, HttpMethod.Patch, DocumentUrl(workspace, issue), new { fields = new { oldLink = Link(second) } }, HttpStatusCode.OK);
        await Write(owner, HttpMethod.Post, path + "/apply", new { }, HttpStatusCode.OK);
        var updated = (await owner.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, issue))).GetProperty("fields");
        Assert.True(JsonElement.DeepEquals(updated.GetProperty("oldLink"), updated.GetProperty("newLink")));
        Assert.Equal(1, Revision(await owner.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, missing))));
    }

    [Fact]
    public async Task BackfillEditorUsesTheWorkspacePersonPickerForAnAssignee()
    {
        await using var host = fixture.OpenHost(false);
        var original = Example("issue-tracker");
        var workspace = await Activate(host, original);
        var settings = host.Services.GetRequiredService<IConfiguration>();
        settings[$"SubjectDirectories:{workspace}:issue:assignee:0:Subject"] = "user-7";
        settings[$"SubjectDirectories:{workspace}:issue:assignee:0:Name"] = "Maya";
        using var owner = host.As("steward", "issue-admins", "issue-editors");
        await CreateIssue(owner, workspace, "Needs a person");
        var candidate = original.DeepClone();
        candidate["documentTypes"]!["issue"]!["fields"]!["assignee"]!["required"] = true;
        var id = await StageMigration(owner, workspace, candidate);
        using var client = host.As("steward", "issue-admins", "issue-editors");
        client.BaseAddress = new Uri(client.BaseAddress!, "api/");
        var api = new InitialProposalClient(client);
        var preview = await api.PreviewAsync(workspace, id, default);
        Assert.Equal("Maya", Assert.Single(preview.BackfillPeople).Choices["user-7"]);
        var markup = await RenderBackfillEditor(original.AsObject(), workspace, preview, api);
        Assert.Contains("backfill-subject", markup);
        Assert.Contains("Choose a person", markup);
        using var reviewer = host.As("reviewer", "issue-reviewers");
        var restricted = await reviewer.GetFromJsonAsync<JsonElement>(ProposalPath(workspace, id));
        Assert.DoesNotContain("user-7", restricted.GetRawText());
    }

    private static async Task<string> RenderBackfillEditor(JsonObject active, Guid workspace, ProposalPreview preview, InitialProposalClient client)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddRazorComponents();
        builder.Services.AddBlazorBlueprintComponents();
        builder.Services.AddSingleton(client);
        await using var app = builder.Build();
        await using var scope = app.Services.CreateAsyncScope();
        await using var renderer = new HtmlRenderer(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<MigrationBackfills>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                ["Active"] = active, ["Preview"] = preview, ["WorkspaceId"] = workspace, ["CanEdit"] = true
            }))).ToHtmlString());
    }
}
