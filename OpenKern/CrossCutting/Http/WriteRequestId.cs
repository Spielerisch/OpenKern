using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.CrossCutting.Http;

internal static class WriteRequestId
{
    public static Guid? Read(IHeaderDictionary headers)
    {
        if (!headers.TryGetValue("Idempotency-Key", out var header)) return null;
        if (header.Count == 1 && Guid.TryParse(header[0], out var key)) return key;
        throw new WorkspaceProblemException(400, "invalid_request_id", "Idempotency-Key must contain one UUID.");
    }
}