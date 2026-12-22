using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using OpenKern.CrossCutting.Persistence;
using Xunit;

namespace OpenKern.Tests;

public sealed class DeliveryPollingTests(WorkspaceApiFixture fixture) : IClassFixture<WorkspaceApiFixture>
{
    [Fact]
    public async Task IdleWorkerStopsReadingEmptyQueues()
    {
        var probes = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var factory = fixture.OpenHost();
        await using var worker = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<OpenKernDbContext>(options => options.LogTo(
                (id, _) => id == RelationalEventId.CommandExecuted,
                data =>
                {
                    var sql = ((CommandExecutedEventData)data).Command.CommandText;
                    if (!sql.Contains("FROM transition_checks") && !sql.Contains("FROM revision_notifications") &&
                        !sql.Contains("FROM transition_attempts")) return;
                    if (Interlocked.Increment(ref probes) >= 5) started.TrySetResult();
                }))));
        using var client = worker.CreateClient();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(TimeSpan.FromSeconds(3));
        // Each of the five lanes reads once at startup and may rescan after LISTEN takes effect.
        Assert.InRange(Volatile.Read(in probes), 5, 10);
    }
}
