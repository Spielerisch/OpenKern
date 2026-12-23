using System.Text.Json;
using System.Text.Json.Nodes;
using OpenKern.Tests;

namespace OpenKern.BoardWalkthrough;

internal static class SeedIssues
{
    internal static async Task<(Guid Workspace, Guid Pending, Guid MissingApproval)> CreateAsync(WalkthroughApi api)
    {
        var definition =
            JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "examples",
                "issue-tracker.json")))!;
        definition["label"] = "Project management";
        definition["translations"]!["de"]!["label"] = "Projektverwaltung";
        var issue = definition["documentTypes"]!["issue"]!;
        var fields = issue["fields"]!;
        fields["resolution"]!.AsObject().Remove("readRoles");
        var relatedProjects = fields["project"]!.DeepClone();
        relatedProjects["label"] = "Related projects";
        relatedProjects["multiple"] = true;
        fields["relatedProjects"] = relatedProjects;
        fields["startDate"] = JsonNode.Parse("""{"type":"date","label":"Start date"}""");
        fields["endDate"] = JsonNode.Parse("""{"type":"date","label":"End date"}""");
        issue["fieldRules"] =
            JsonNode.Parse("""[{"field":"endDate","operator":"greaterThan","otherField":"startDate"}]""");

        var workflow = issue["workflow"]!;
        workflow["stateOrder"] = new JsonArray("todo", "inProgress", "inReview", "done");
        var transitions = workflow["transitions"]!;
        transitions["closeDuplicate"] = transitions["close"]!.DeepClone();
        transitions["closeDuplicate"]!["label"] = "Close as duplicate";
        DemoRoles.Apply(definition);
        DemoRoles.AddService(definition, "bootstrap", "walkthrough-bootstrap", """
            {
              "project": {"actions":["create","read"]},
              "issue": {"actions":["create","read","edit"],"transitions":["start","review","close"]}
            }
            """);
        DemoRoles.AddService(definition, "issueReview", "walkthrough-reviewer",
            """{"issue":{"actions":["read"]}}""");

        using var creator = await api.ServiceClientAsync("bootstrap");
        var staged = await Post(creator, "/api/workspaces", definition);
        var workspace = staged.GetProperty("workspaceId").GetGuid();
        var proposal = staged.GetProperty("proposalId").GetGuid();
        BindLocalReceiver(api, workspace);
        api.SeedSubjectDirectory(workspace, "issue", "assignee");
        using var applied = await creator.ApplyReviewedAsync($"/api/workspaces/{workspace}/proposals/{proposal}");
        applied.EnsureSuccessStatusCode();

        return await SeedProjectIssuesAsync(workspace, creator);
    }

    private static async Task<(Guid Workspace, Guid Pending, Guid MissingApproval)> SeedProjectIssuesAsync(Guid workspace, HttpClient creator)
    {
        var docs = $"/api/workspaces/{workspace}/documents";
        var billing = (await Post(creator, docs, new { typeId = "project", fields = new { name = "Billing" } }))
            .GetProperty("documentId").GetGuid();
        await Post(creator, docs, new { typeId = "project", fields = new { name = "Customer portal" } });

        async Task<Guid> Issue(string title, string assignee)
        {
            var result = await Post(creator, docs,
                new { typeId = "issue", fields = new { title, assignee, project = billing } });
            return result.GetProperty("documentId").GetGuid();
        }

        async Task<Guid> InProgress(string title, string assignee)
        {
            var id = await Issue(title, assignee);
            await Post(creator, $"{docs}/{id}/transitions/start", new { expectedRevision = 1 });
            return id;
        }

        await InProgress("Align warehouse labels", "admin");
        var pending = await InProgress("Fix invoice rounding", "admin");
        await Post(creator, $"{docs}/{pending}/transitions/close",
            new { fields = new { resolution = "Rounding corrected" }, expectedRevision = 2 });
        var review = await InProgress("Clarify payment terms", "admin");
        await Post(creator, $"{docs}/{review}/transitions/review", new { expectedRevision = 2 });
        await Issue("Add invoice reference to receipts", "editor");
        var missingApproval = await InProgress("Review supplier terms", "reader");
        await CreateRolloutIssuesAsync(creator, docs);
        return (workspace, pending, missingApproval);
    }

    private static async Task CreateRolloutIssuesAsync(HttpClient creator, string docs)
    {
        string[] projects =
        [
            "Billing", "Customer portal", "Shipping", "Inventory", "Supplier onboarding", "Returns", "Order routing",
            "Stocktake", "Payments", "Reporting", "Catalog", "Scheduling", "Purchasing", "Invoices", "Fulfillment",
            "Dispatch", "Receiving", "Approvals", "Equipment", "Warehouse"
        ];
        string[] assignees = ["admin", "reader", "editor"];
        string[] actions = ["Verify", "Review", "Update", "Reconcile", "Trace", "Check", "Validate", "Document", "Retest", "Confirm"];
        string[] topics =
        [
            "invoice totals", "account permissions", "delivery windows", "product labels", "duplicate entries",
            "missing references", "status changes", "rounding rules", "handoff notes", "date filters"
        ];
        var projectIds = new List<Guid>();
        const int issueCount = 1_000;
        Console.WriteLine(FormattableString.Invariant(
            $"Seeding {issueCount:N0} issues across {projects.Length} rollout projects…"));
        foreach (var name in projects)
        {
            var result = await Post(creator, docs, new { typeId = "project", fields = new { name = $"{name} rollout" } });
            projectIds.Add(result.GetProperty("documentId").GetGuid());
        }

        for (var index = 0; index < issueCount; index++)
        {
            var project = index % projects.Length;
            var action = actions[index / projects.Length % actions.Length];
            var topic = topics[index / actions.Length % topics.Length];
            var title = $"{action} {topic} · {projects[project]} QA-{index + 1:D4}";
            var fields = new { title, assignee = assignees[index % assignees.Length], project = projectIds[project] };
            var issue = await Post(creator, docs, new { typeId = "issue", fields });
            // Rotate the state after each round of assignments so every assignee gets all three lanes.
            var steps = index / assignees.Length % 3;
            var transitions = $"{docs}/{issue.GetProperty("documentId").GetGuid()}/transitions";
            if (steps >= 1) await Post(creator, $"{transitions}/start", new { expectedRevision = 1 });
            if (steps == 2) await Post(creator, $"{transitions}/review", new { expectedRevision = 2 });
        }
    }

    private static void BindLocalReceiver(WalkthroughApi api, Guid workspace)
    {
        var config = api.Services.GetRequiredService<IConfiguration>();
        var prefix = $"Destinations:{workspace}:";
        config[prefix + "issue-review:Endpoint"] = $"http://127.0.0.1:{Walkthrough.Port}/walkthrough/review";
        config[prefix + "issue-review:BearerToken"] = api.WebhookToken;
        config[prefix + "issue-reporting:BearerToken"] = api.WebhookToken;
        config[prefix + "issue-review:ReceiverSubject"] = "walkthrough-reviewer";
        config[prefix + "issue-reporting:Endpoint"] = $"http://127.0.0.1:{Walkthrough.Port}/walkthrough/notify";
    }

    private static async Task<JsonElement> Post(HttpClient client, string path, object payload)
    {
        using var response = await client.PostAsJsonAsync(path, payload);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
