using Microsoft.JSInterop;

namespace OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.DataAccess;

internal sealed class StudioDraftStorage(IJSRuntime js)
{
    private readonly Dictionary<string, Write> _pending = new(StringComparer.Ordinal);

    internal async Task<(string? Value, bool Available)> ReadAsync(string key, CancellationToken ct)
    {
        if (_pending.TryGetValue(key, out var write)) return (write.Value, false);
        try
        {
            return (await js.InvokeAsync<string?>("sessionStorage.getItem", ct, key), true);
        }
        catch (JSException)
        {
            return (null, false);
        }
    }

    internal async Task<bool> WriteAsync(string key, string? value, CancellationToken ct)
    {
        var write = new Write(value);
        _pending[key] = write;
        try
        {
            if (value is null) await js.InvokeVoidAsync("sessionStorage.removeItem", ct, key);
            else await js.InvokeVoidAsync("sessionStorage.setItem", ct, key, value);
            if (ReferenceEquals(_pending.GetValueOrDefault(key), write)) _pending.Remove(key);
            return true;
        }
        catch (JSException)
        {
            return false;
        }
    }

    // Keep the most recent write, including a removal, when storage is unavailable.
    // The setup page supplies a key only after checking the current identity and rights.
    private sealed record Write(string? Value);
}