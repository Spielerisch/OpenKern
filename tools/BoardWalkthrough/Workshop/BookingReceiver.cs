using System.Text.Json;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;

namespace OpenKern.BoardWalkthrough.Workshop;

// Each walkthrough starts one receiver alongside a fresh disposable workspace.
internal sealed class BookingReceiver(ReceiverConnection api) : IDisposable
{
    private sealed record Slot(Guid Document, Guid Attempt, Guid Equipment, DateOnly Start, DateOnly End);

    private readonly List<Slot> slots = [];
    private readonly SemaphoreSlim gate = new(1);

    internal async Task<IResult> CheckAsync(Guid workspace, BookingEnvelope envelope, CancellationToken ct)
    {
        using var receiver = await api.OpenAsync(ct);
        var root = $"/api/workspaces/{workspace}";
        var check = await receiver.GetFromJsonAsync<ProposedCheck>($"{root}/checks/{envelope.CheckId}", ct);
        if (check?.TransactionId != "confirm") return Results.BadRequest();
        var fields = check.Fields;
        var requested = new Slot(check.DocumentId, check.AttemptId, fields["equipment"].GetGuid(),
            fields["start"].Deserialize<DateOnly>(), fields["end"].Deserialize<DateOnly>());

        await gate.WaitAsync(ct);
        try
        {
            if (slots.Any(slot => slot.Attempt == requested.Attempt)) return Results.Ok(new { accepted = true });
            var equipment = await receiver.GetFromJsonAsync<JsonElement>($"{root}/documents/{requested.Equipment}", ct);
            if (equipment.GetProperty("state").GetString() != "available")
                return Decline(check.CheckId, "This equipment is under maintenance.");

            var overlaps = slots.Where(slot => slot.Equipment == requested.Equipment &&
                slot.Start < requested.End && requested.Start < slot.End).ToArray();
            foreach (var slot in overlaps)
            {
                // Approval can arrive after the kernel has cancelled or expired an attempt.
                var attempt = await receiver.GetFromJsonAsync<AttemptDetails>(
                    $"{root}/documents/{slot.Document}/attempts/{slot.Attempt}", ct);
                switch (attempt?.Status)
                {
                    case "declined" or "expired" or "cancelled":
                        slots.Remove(slot);
                        break;
                    case "accepted" or "pending":
                        return Decline(check.CheckId, "This equipment is already reserved for part of that period.");
                    default:
                        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                }
            }

            slots.Add(requested);
        }
        finally
        {
            gate.Release();
        }
        // Leave the pending request visible long enough to inspect or cancel it in the walkthrough.
        await Task.Delay(TimeSpan.FromSeconds(5), ct);
        Console.Error.WriteLine($"[Workshop booking] Approved check {check.CheckId} for reservation {requested.Document}.");
        return Results.Ok(new { accepted = true });
    }

    private static IResult Decline(Guid checkId, string reason)
    {
        Console.Error.WriteLine($"[Workshop booking] Declined check {checkId}. {reason}");
        return Results.Ok(new { accepted = false, reason });
    }

    public void Dispose() => gate.Dispose();
}

internal sealed record BookingEnvelope(Guid CheckId);
