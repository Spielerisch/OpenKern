using Microsoft.JSInterop;
using OpenKern.Client.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Client.Components.QueriesAndExport.Views.DataAccess;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed class PrivateViewTests
{
    [Fact]
    public async Task LayoutFollowsTheAccountWorkspaceAndDocumentTypeAcrossReloads()
    {
        var browser = new BrowserStorage();
        var store = new PrivateViewStore(browser);
        var actor = new ActorIdentity("https://id.test/one", "reader");
        var workspace = Guid.NewGuid();

        Assert.Null(await store.ReadLayoutAsync(actor, workspace, "issue", default));
        await store.SaveLayoutAsync(actor, workspace, "issue", "board");
        var reopened = new PrivateViewStore(browser);
        Assert.Equal("board", await reopened.ReadLayoutAsync(actor, workspace, "issue", default));
        Assert.Null(await reopened.ReadLayoutAsync(new(actor.Issuer, "editor"), workspace, "issue", default));
        Assert.Null(await reopened.ReadLayoutAsync(new("https://id.test/two", actor.Subject), workspace, "issue", default));
        Assert.Null(await reopened.ReadLayoutAsync(actor, Guid.NewGuid(), "issue", default));
        Assert.Null(await reopened.ReadLayoutAsync(actor, workspace, "task", default));

        await reopened.SaveLayoutAsync(actor, workspace, "issue", "table");
        Assert.Equal("table", await store.ReadLayoutAsync(actor, workspace, "issue", default));
    }

    [Fact]
    public async Task InvalidOrUnavailableLayoutStorageLeavesTheDefaultUsable()
    {
        var actor = new ActorIdentity("issuer", "reader");
        var workspace = Guid.NewGuid();
        var browser = new BrowserStorage();
        var store = new PrivateViewStore(browser);
        await browser.InvokeAsync<object?>("localStorage.setItem",
            [$"openkern.view-layout.v1/issuer/reader/{workspace:D}/issue", "invalid"]);
        Assert.Null(await store.ReadLayoutAsync(actor, workspace, "issue", default));

        browser.Blocked = true;
        await store.SaveLayoutAsync(actor, workspace, "issue", "board");
        Assert.Null(await store.ReadLayoutAsync(actor, workspace, "issue", default));
    }

    [Fact]
    public async Task PrivatePreferencesAreScopedToIssuerSubjectAndWorkspace()
    {
        var browser = new BrowserStorage();
        var store = new PrivateViewStore(browser);
        var lukas = new ActorIdentity("https://id.test/one", "lukas");
        var maya = new ActorIdentity(lukas.Issuer, "maya");
        var otherIssuer = new ActorIdentity("https://id.test/two", "lukas");
        var inventory = Guid.NewGuid();
        var issues = Guid.NewGuid();
        var view = new PrivateView(Guid.NewGuid(), "Low stock first", "stockOnHand", "table", "asc");

        await store.SaveAsync(lukas, inventory, view);
        Assert.Empty(await store.ListAsync(maya, inventory, default));
        Assert.Empty(await store.ListAsync(otherIssuer, inventory, default));
        Assert.Empty(await store.ListAsync(lukas, issues, default));

        var renamed = view with { Name = "Reorder soon" };
        await store.SaveAsync(lukas, inventory, renamed);
        Assert.Equal(renamed, Assert.Single(await new PrivateViewStore(browser).ListAsync(lukas, inventory, default)));
        await store.SaveAsync(maya, inventory, view);
        await store.DeleteAsync(lukas, inventory, view.Id);
        Assert.Empty(await store.ListAsync(lukas, inventory, default));
        Assert.Equal(view, Assert.Single(await store.ListAsync(maya, inventory, default)));
    }

    [Fact]
    public async Task IndependentQueriesRoundTripWithoutASharedSource()
    {
        var store = new PrivateViewStore(new BrowserStorage());
        var actor = new ActorIdentity("issuer", "reader");
        var workspace = Guid.NewGuid();
        var view = new PrivateView(Guid.NewGuid(), "My issues", "", "table", null)
        {
            Query = new("issue")
            {
                Columns = ["title"], Sort = new("title", "asc"), Filter = new("all",
                    [new("assignee", null, "equals", default) { Actor = "subject" }])
            }
        };
        await store.SaveAsync(actor, workspace, view);
        var saved = Assert.Single(await store.ListAsync(actor, workspace, default));
        Assert.Equal(view.Id, saved.Id);
        Assert.Equal("title", Assert.Single(saved.Query!.Columns!));
        Assert.Equal("subject", Assert.Single(saved.Query.Filter!.Conditions).Actor);
        Assert.Empty(await store.ListAsync(new("issuer", "another"), workspace, default));
    }

    private sealed class BrowserStorage : IJSRuntime, IJSObjectReference
    {
        private readonly Dictionary<string, string> _entries = [];
        public bool Blocked { get; set; }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }

        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args)
        {
            return InvokeAsync<T>(identifier, default, args);
        }

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken ct, object?[]? args)
        {
            if (Blocked) throw new JSException("Storage blocked");
            var key = (string)args![0]!;
            switch (identifier)
            {
                case "import": return ValueTask.FromResult((T)(object)this);
                case "list":
                    return ValueTask.FromResult((T)(object)_entries
                        .Where(entry => entry.Key.StartsWith(key, StringComparison.Ordinal))
                        .Select(entry => entry.Value).ToArray());
                case "localStorage.getItem": return ValueTask.FromResult((T)(object?)_entries.GetValueOrDefault(key)!);
                case "localStorage.setItem": _entries[key] = (string)args[1]!; break;
                case "localStorage.removeItem": _entries.Remove(key); break;
                default: throw new InvalidOperationException(identifier);
            }

            return ValueTask.FromResult(default(T)!);
        }
    }
}
