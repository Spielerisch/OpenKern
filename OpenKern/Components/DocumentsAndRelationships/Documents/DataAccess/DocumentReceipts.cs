using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.DataAccess;

internal sealed class DocumentReceipts(OpenKernDbContext db, IConfiguration configuration) : IDocumentReceipts
{
    private DocumentReceipt? reservation;

    public async Task<DocumentWriteResult?> ReplayAsync(Guid workspaceId, ActorIdentity actor, Guid key,
        string operation, string target, long? expectedRevision, JsonElement fields, CancellationToken ct)
    {
        var digest = Digest(workspaceId, actor, key, operation, target, expectedRevision, fields);
        var existing = await db.Read<DocumentReceipt>().SingleOrDefaultAsync(r => r.WorkspaceId == workspaceId &&
            r.Issuer == actor.Issuer && r.Subject == actor.Subject && r.Key == key, ct);
        if (existing is not null)
        {
            if (!CryptographicOperations.FixedTimeEquals(existing.Digest, digest))
                throw new WorkspaceProblemException(409, "request_id_reused",
                    "The request ID belongs to a different write.");
            return new DocumentWriteResult(existing.Status, existing.DocumentId, existing.Revision, existing.AttemptId);
        }

        reservation = new DocumentReceipt
        {
            WorkspaceId = workspaceId, Issuer = actor.Issuer, Subject = actor.Subject, Key = key, Digest = digest
        };
        db.Add(reservation);
        // Reserve before document constraints or revision checks. A racing insert rolls
        // back and retries in a fresh transaction, where the winner's receipt is visible.
        await db.SaveChangesAsync(ct);
        return null;
    }

    public void Record(DocumentWriteResult result)
    {
        if (reservation is null) throw new InvalidOperationException("The write has no receipt reservation.");
        reservation.Status = result.Status;
        reservation.DocumentId = result.DocumentId;
        reservation.Revision = result.Revision;
        reservation.AttemptId = result.AttemptId;
    }

    public void RecordArchivedAction(DocumentWriteResult result, string action, string? state)
    {
        Record(result);
        if (state is null) return;
        var receipt = reservation!;
        receipt.ArchivedStateDigest = StateDigest(receipt.WorkspaceId,
            new ActorIdentity(receipt.Issuer, receipt.Subject), receipt.Key,
            result.DocumentId, action, state);
    }

    public async Task<bool> CanReplayInStatesAsync(Guid workspaceId, ActorIdentity actor, Guid key, Guid documentId,
        string action, IReadOnlyList<string> allowedStates, CancellationToken ct)
    {
        var witness = await db.Read<DocumentReceipt>().Where(r =>
                r.WorkspaceId == workspaceId && r.Issuer == actor.Issuer &&
                r.Subject == actor.Subject && r.Key == key && r.DocumentId == documentId)
            .Select(r => r.ArchivedStateDigest).SingleOrDefaultAsync(ct);
        return witness is not null && allowedStates.Any(state => CryptographicOperations.FixedTimeEquals(witness,
            StateDigest(workspaceId, actor, key, documentId, action, state)));
    }

    private byte[] StateDigest(Guid workspaceId, ActorIdentity actor, Guid key, Guid documentId, string action,
        string state)
    {
        return Digest(workspaceId, actor, key, "archivedState/" + action, documentId.ToString("D"), null,
            JsonSerializer.SerializeToElement(state));
    }

    private byte[] Digest(Guid workspaceId, ActorIdentity actor, Guid requestId, string operation, string target,
        long? expectedRevision, JsonElement fields)
    {
        byte[] key;
        try
        {
            key = Convert.FromBase64String(configuration["DocumentWrites:ReceiptKey"] ?? "");
        }
        catch (FormatException)
        {
            throw MissingKey();
        }

        if (key.Length < 32) throw MissingKey();

        var bytes = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(bytes);
        writer.WriteStartArray();
        writer.WriteStringValue(workspaceId);
        writer.WriteStringValue(actor.Issuer);
        writer.WriteStringValue(actor.Subject);
        writer.WriteStringValue(requestId);
        writer.WriteStringValue(operation);
        writer.WriteStringValue(target);
        if (expectedRevision.HasValue) writer.WriteNumberValue(expectedRevision.Value);
        else writer.WriteNullValue();
        try
        {
            WriteCanonical(writer, fields);
        }
        catch (InvalidOperationException)
        {
            throw new WorkspaceProblemException(400, "invalid_request", "Invalid JSON field values.");
        }

        writer.WriteEndArray();
        writer.Flush();
        return HMACSHA256.HashData(key, bytes.WrittenSpan);
    }

    private static WorkspaceProblemException MissingKey()
    {
        return new WorkspaceProblemException(503, "receipt_key_unavailable",
            "The installation needs a durable receipt signing key for keyed writes.");
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var p in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(p.Name);
                    WriteCanonical(writer, p.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray()) WriteCanonical(writer, item);
                writer.WriteEndArray();
                break;
            case JsonValueKind.Number when value.TryGetDecimal(out var number):
                var normalized = number.ToString("G29", CultureInfo.InvariantCulture);
                using (var exact = JsonDocument.Parse(normalized))
                {
                    writer.WriteRawValue(JsonElement.DeepEquals(value, exact.RootElement)
                        ? normalized
                        : value.GetRawText());
                }

                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }
}