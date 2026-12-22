namespace OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.Components;

public sealed class StudioEditSession
{
    internal Func<Task<bool>> Confirm { get; set; } = () => Task.FromResult(true);
    internal bool CanEdit { get; set; } = true;
    internal bool Pending { get; private set; }
    internal event Action? Changed;

    internal void Mark()
    {
        SetPending(true);
    }

    internal void Clear()
    {
        SetPending(false);
    }

    private void SetPending(bool pending)
    {
        if (Pending == pending) return;
        Pending = pending;
        Changed?.Invoke();
    }

    internal async Task<bool> LeaveAsync()
    {
        if (Pending && !await Confirm()) return false;
        Clear();
        return true;
    }
}