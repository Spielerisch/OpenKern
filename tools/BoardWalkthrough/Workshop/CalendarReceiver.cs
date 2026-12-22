using System.Text.Json;
using System.Text.Json.Serialization;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

namespace OpenKern.BoardWalkthrough.Workshop;

internal sealed class CalendarReceiver(ReceiverConnection api, bool retryOnce)
{
    private sealed record Appointment([property: JsonInclude] Guid DocumentId, long Revision, string Purpose,
        string Equipment, DateOnly Start, [property: JsonInclude] DateOnly ReturnDate, int Deliveries);

    private readonly Dictionary<(Guid Workspace, Guid Document, long Revision), Appointment> appointments = [];
    private readonly Lock gate = new();
    private bool simulateLostAcknowledgment = retryOnce;

    internal IResult Inspect()
    {
        lock (gate) return Results.Ok(appointments.Values.OrderBy(entry => entry.Start).ToArray());
    }

    internal async Task<IResult> NotifyAsync(Guid workspace, RevisionNotice notice, CancellationToken ct)
    {
        using var receiver = await api.OpenAsync(ct);
        var root = $"/api/workspaces/{workspace}/documents";
        var revision = await receiver.GetFromJsonAsync<DocumentRevision>(
            $"{root}/{notice.DocumentId}/revisions/{notice.Revision}", ct);
        if (revision is not { TypeId: "reservation", TransactionId: "confirm", ToState: "confirmed" })
            return Results.BadRequest();

        var fields = revision.Fields;
        var equipmentId = fields.GetProperty("equipment").GetGuid();
        var equipment = await receiver.GetFromJsonAsync<DocumentView>($"{root}/{equipmentId}", ct);
        var appointment = new Appointment(revision.DocumentId, revision.Revision, fields.GetProperty("purpose").GetString()!,
            equipment!.Fields.GetProperty("name").GetString()!, fields.GetProperty("start").Deserialize<DateOnly>(),
            fields.GetProperty("end").Deserialize<DateOnly>(), 1);
        var key = (workspace, revision.DocumentId, revision.Revision);
        lock (gate)
        {
            if (appointments.TryGetValue(key, out var existing))
                appointment = existing with { Deliveries = existing.Deliveries + 1 };
            appointments[key] = appointment;
            Console.Error.WriteLine($"[Workshop calendar] {appointment.Purpose} · {appointment.Equipment} · " +
                $"revision {appointment.Revision}, delivery {appointment.Deliveries}");
            if (simulateLostAcknowledgment)
            {
                simulateLostAcknowledgment = false;
                Console.Error.WriteLine("[Workshop calendar] Saved the appointment. Returning HTTP 503 once to exercise redelivery.");
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }
        return Results.NoContent();
    }
}
