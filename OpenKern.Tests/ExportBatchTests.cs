using System.Data.Common;
using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using OpenKern.Components.QueriesAndExport.Exports.Business;
using OpenKern.Components.QueriesAndExport.Exports.Contracts;
using OpenKern.CrossCutting.Persistence;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task CsvReadsBoundedBatchesInViewOrderUnderConditionalPermissions()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var workspace = await Activate(host, definition);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenKernDbContext>();
        // Equal sort keys span several batches. Half of the matching rows are hidden.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO documents (workspace_id, document_id, type_id, state, revision, fields, write_fence)
            SELECT {workspace}, gen_random_uuid(), 'issue', 'todo', 1,
                jsonb_build_object('title', 'Report ' || (i % 3),
                                   'assignee', CASE WHEN i % 2 = 0 THEN 'mia' ELSE 'hidden' END), 1
            FROM generate_series(1, 2010) i
            """);
        var expected = await db.Database.SqlQuery<Guid>($"""
            SELECT document_id FROM documents WHERE workspace_id = {workspace} AND fields->>'assignee' = 'mia'
            ORDER BY fields->>'title' COLLATE "C" DESC, document_id
            """).ToArrayAsync();

        var transactions = 0;
        var batches = new List<int>();
        await using var streamHost = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<OpenKernDbContext>(options => options.LogTo(
                (id, _) => id == RelationalEventId.TransactionStarted || id == RelationalEventId.CommandExecuted,
                data =>
                {
                    if (data.EventId == RelationalEventId.TransactionStarted) transactions++;
                    if (data is CommandExecutedEventData command)
                        foreach (DbParameter parameter in command.Command.Parameters)
                            if (parameter.Value is Guid[] ids) batches.Add(ids.Length);
                }))));
        using var analyst = host.As("mia", "issue-assignees", "issue-exporters");
        using var stream = streamHost.CreateClient();
        stream.DefaultRequestHeaders.Authorization = analyst.DefaultRequestHeaders.Authorization;
        var csv = await stream.GetStringAsync(
            $"/api/workspaces/{workspace}/views/export.csv?viewId=openIssues&sortDirection=desc&text=Report");
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(1005, expected.Length);
        Assert.Equal(expected, lines.Skip(1).Select(line => Guid.Parse(line.AsSpan(1, 36))));
        Assert.NotEmpty(batches);
        Assert.All(batches, size => Assert.InRange(size, 1, 100));
        // One header and eleven data snapshots. Allow rechecks for concurrent DB activity.
        Assert.InRange(transactions, 12, 24);
    }

    [Fact]
    public async Task CsvRefreshesEditedRowsAndConditionalReadAccessWithinOneBatch()
    {
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, Example("issue-tracker"));
        using var editor = host.As("editor", "issue-editors");
        using var reader = host.As("mia", "issue-assignees", "issue-exporters");
        Task<Guid> Issue(string title) =>
            CreateDocument(editor, workspace, "issue", new { title, assignee = "mia" });
        var first = await Issue("A");
        var hidden = await Issue("B");
        var edited = await Issue("C");
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var streamHost = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddScoped<CsvExports>();
            services.AddScoped<ICsvExports>(provider =>
                new PausedExport(provider.GetRequiredService<CsvExports>(), paused, resume));
        }));
        using var stream = streamHost.CreateClient();
        stream.DefaultRequestHeaders.Authorization = reader.DefaultRequestHeaders.Authorization;
        var pending = stream.GetStringAsync($"/api/workspaces/{workspace}/views/export.csv?viewId=openIssues");
        try
        {
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Write(editor, HttpMethod.Patch, DocumentUrl(workspace, hidden),
                new { fields = new { assignee = "someone-else" } }, HttpStatusCode.OK);
            await Write(editor, HttpMethod.Patch, DocumentUrl(workspace, edited),
                new { fields = new { title = "Updated" } }, HttpStatusCode.OK);
            await Write(editor, HttpMethod.Patch, DocumentUrl(workspace, first),
                new { fields = new { title = "Z" } }, HttpStatusCode.OK);
        }
        finally
        {
            resume.TrySetResult();
        }
        var lines = (await pending).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Contains(first.ToString(), lines[1]);
        Assert.Contains(edited.ToString(), lines[2]);
        Assert.Contains("Updated", lines[2]);
    }
}
