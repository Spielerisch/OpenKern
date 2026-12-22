using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenKern.Client.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task RelatedRecordPickerAndMembershipCommandsPreserveAnInvisibleLink()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        definition["roles"]!["receiver"]!["documents"]!["issue"]!["actions"]!.AsArray().Add("edit");
        definition["documentTypes"]!["issue"]!["fields"]!["projects"] = JsonNode.Parse(
            """{"label":"Projects","type":"reference","targetType":"project","multiple":true,"onTargetDelete":"preserve"}""");
        var workspace = await Activate(host, definition);
        using var editor = host.As("owner", "issue-editors", "issue-admins");
        using var client = host.As("restricted", "issue-services");
        client.BaseAddress = new Uri(client.BaseAddress!, "api/");
        var api = new DocumentWorkspaceClient(client);
        var hidden = await CreateDocument(editor, workspace, "project", new { name = "Hidden" });
        var target = await CreateDocument(editor, workspace, "project", new { name = "Portal" });
        var destination = await CreateDocument(editor, workspace, "project", new { name = "Billing" });
        var issue = await CreateDocument(editor, workspace, "issue", new { title = "Alpha", projects = new[] { hidden } });
        await CreateDocument(editor, workspace, "issue", new { title = "Beta" });
        await GrantIncomingRead(editor, workspace, target, "restricted");
        await GrantIncomingRead(editor, workspace, destination, "restricted");
        var relation = Assert.Single(await api.RelationshipsAsync(workspace, target, default),
            item => item.Field.FieldId == "projects");
        Assert.True(relation.CanAdd);
        Assert.False(relation.Field.CanReplaceSet);
        var choices = await api.MembersAsync(workspace, target, relation, 0, default, true, "alpha");
        var choice = Assert.Single(choices.Items);
        Assert.Equal(issue, choice.DocumentId);
        Assert.True(choice.CanChangeMembership);
        Assert.False(choice.CanMove);
        var change = new LinkMembershipRequest("issue", "projects", issue, choice.Revision);
        var key = Guid.NewGuid();
        var result = await api.SetMembershipAsync(workspace, target, change, true, key, default);
        Assert.Equal(result, await api.SetMembershipAsync(workspace, target, change, true, key, default));
        var url = DocumentUrl(workspace, issue);
        await AssertProjects(editor, url, 2, hidden, target);
        Assert.Empty((await api.MembersAsync(workspace, target, relation, 0, default, true, "alpha")).Items);
        Assert.Equal(1, (await api.MembersAsync(workspace, target, relation, 0, default, true)).Total);
        var linked = Assert.Single((await api.MembersAsync(workspace, target, relation, 0, default)).Items);
        Assert.True(linked.CanChangeMembership);
        var stale = await Assert.ThrowsAsync<DocumentRequestException>(() =>
            api.SetMembershipAsync(workspace, target, change, false, Guid.NewGuid(), default));
        Assert.Equal("stale_revision", stale.Code);
        var move = new { ownerType = "issue", field = "projects", documentId = issue, newTargetId = destination,
            expectedRevision = linked.Revision };
        var moveKey = Guid.NewGuid();
        var path = DocumentUrl(workspace, target) + "/incoming/move";
        await Write(client, HttpMethod.Post, path, move, HttpStatusCode.OK, moveKey);
        await Write(client, HttpMethod.Post, path, move, HttpStatusCode.OK, moveKey);
        await AssertProjects(editor, url, 3, hidden, destination);
        Assert.Empty((await api.MembersAsync(workspace, target, relation, 0, default)).Items);
        await api.SetMembershipAsync(workspace, destination, change with { ExpectedRevision = 3 },
            false, Guid.NewGuid(), default);
        await AssertProjects(editor, url, 4, hidden);
        foreach (var id in new[] { hidden, target, destination })
            Assert.Equal(1, Revision(await editor.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, id))));
        await AssertIncoming(editor, DocumentUrl(workspace, hidden) + "/incoming?ownerType=issue&field=projects", issue);
    }

    [Fact]
    public async Task MultipleLinksRespectEligibilityMembershipAndCurrentTargetVisibility()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        definition["roles"]!["receiver"]!["documents"]!["issue"]!["actions"]!.AsArray().Add("edit");
        var field = JsonNode.Parse(
                """{"label":"Projects","type":"reference","targetType":"project","multiple":true,"eligibleStates":["open"],"onTargetDelete":"preserve"}""")
            !;
        definition["documentTypes"]!["issue"]!["fields"]!["projects"] = field;
        var workspace = await Activate(host, definition);
        using var editor = host.As("owner", "issue-editors", "issue-admins");
        using var service = host.As("receiver", "issue-services");
        var first = await CreateDocument(editor, workspace, "project", new { name = "First" });
        var second = await CreateDocument(editor, workspace, "project", new { name = "Second" });
        var issue = await CreateDocument(editor, workspace, "issue",
            new { title = "Team issue", projects = new[] { first } });
        var url = DocumentUrl(workspace, issue);
        var incoming = DocumentUrl(workspace, second) + "/incoming";
        const string list = "?ownerType=issue&field=projects";
        var command = new { ownerType = "issue", field = "projects", documentId = issue, expectedRevision = 1 };
        var key = Guid.NewGuid();
        await Write(editor, HttpMethod.Post, incoming + "/add", command, HttpStatusCode.OK, key);
        await Write(editor, HttpMethod.Post, incoming + "/add", command, HttpStatusCode.OK, key);
        await AssertIncoming(editor, incoming + list, issue);
        await AssertIncoming(editor, DocumentUrl(workspace, first) + "/incoming" + list, issue);
        await Transition(editor, DocumentUrl(workspace, second), "close", 1);
        await Error(
            await editor.PostAsJsonAsync(DocumentsUrl(workspace),
                new { typeId = "issue", fields = new { title = "Ineligible", projects = new[] { second } } }),
            HttpStatusCode.UnprocessableEntity, "invalid_reference");
        await Error(await editor.PatchAsJsonAsync(url, new { fields = new { projects = new[] { first, first } } }),
            HttpStatusCode.UnprocessableEntity, "invalid_field");
        var previous = await editor.GetFromJsonAsync<JsonElement>(url + "/revisions/2");
        Assert.Equal(new[] { first, second }.Order(), ReadIds(previous.GetProperty("fields"), "projects").Order());

        await GrantIncomingRead(editor, workspace, first, "receiver");
        var filtered = await service.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(new[] { first }, ReadIds(filtered.GetProperty("fields"), "projects"));
        Assert.DoesNotContain(second.ToString(),
            (await service.GetFromJsonAsync<JsonElement>(url + "/history")).GetRawText());
        await Error(await service.GetAsync(incoming + list), HttpStatusCode.Forbidden);
        await Error(await service.PatchAsJsonAsync(url, new { fields = new { projects = new[] { first, second } } }),
            HttpStatusCode.Forbidden);
        using var newMember = host.As("second-reader", "issue-services");
        await GrantIncomingRead(editor, workspace, second, "second-reader");
        var entry = await newMember.GetFromJsonAsync<JsonElement>(url + "/revisions/2");
        var delta = entry.GetProperty("changes").GetProperty("projects");
        Assert.Equal(JsonValueKind.Null, delta.GetProperty("oldValue").ValueKind);
        Assert.Equal(new[] { second }, ReadIds(delta, "newValue"));
        Assert.DoesNotContain(first.ToString(), entry.GetRawText());

        field["showRestrictedIds"] = true;
        var proposal = ProposalPath(workspace, await StageMigration(editor, workspace, definition));
        await Write(editor, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);
        foreach (var path in new[] { url, url + "/revisions/2" })
        {
            var visible = await service.GetFromJsonAsync<JsonElement>(path);
            Assert.Equal(new[] { first, second }.Order(), ReadIds(visible.GetProperty("fields"), "projects").Order());
            Assert.Equal(new[] { second }, ReadIds(visible.GetProperty("restrictedReferences"), "projects"));
            Assert.DoesNotContain("Second", visible.GetRawText());
        }

        await Error(await service.GetAsync(incoming + list), HttpStatusCode.Forbidden);
        await Error(await service.PatchAsJsonAsync(url, new { fields = new { projects = new[] { first } } }),
            HttpStatusCode.Forbidden, "forbidden");
        await AssertProjects(editor, url, 2, first, second);

        await Write(editor, HttpMethod.Post, DocumentUrl(workspace, second) + "/archive", new { expectedRevision = 2 },
            HttpStatusCode.OK);
        using var eraser = host.As("eraser", "issue-deleters");
        await Write(eraser, HttpMethod.Post, DocumentUrl(workspace, second) + "/delete", new { expectedRevision = 3 },
            HttpStatusCode.OK);
        var after = await editor.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(new[] { second }, ReadIds(after.GetProperty("deletedReferenceIds"), "projects"));
        var restricted = await service.GetFromJsonAsync<JsonElement>(url);
        Assert.False(restricted.TryGetProperty("deletedReferences", out _));
        Assert.Equal(new[] { second }, ReadIds(restricted.GetProperty("restrictedReferences"), "projects"));
        var fromFirst = DocumentUrl(workspace, first) + "/incoming";
        await Write(service, HttpMethod.Post, fromFirst + "/remove",
            new { ownerType = "issue", field = "projects", documentId = issue, expectedRevision = 2 },
            HttpStatusCode.OK);
        await AssertIncoming(editor, fromFirst + list);
        Assert.Equal(new[] { second },
            ReadIds((await editor.GetFromJsonAsync<JsonElement>(url)).GetProperty("fields"), "projects"));
    }

    private static Guid[] ReadIds(JsonElement fields, string field)
    {
        return fields.GetProperty(field).EnumerateArray().Select(value => value.GetGuid()).ToArray();
    }
}
