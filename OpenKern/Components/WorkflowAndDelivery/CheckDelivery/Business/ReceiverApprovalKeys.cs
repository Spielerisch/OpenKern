using System.Security.Cryptography;
using System.Text.Json;
using OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Data;
using OpenKern.Components.WorkflowAndDelivery.CheckDelivery.DataAccess;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;

namespace OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Business;

internal sealed class ReceiverApprovalKeys(ICheckStore store, IConfiguration configuration)
{
    public async Task<byte[]> ForWorkspaceAsync(Guid workspaceId, CancellationToken ct)
    {
        var key = await store.DeliveryKeyAsync(workspaceId, ct);
        var encoded = configuration["DocumentWrites:ReceiptKey"];
        if (string.IsNullOrEmpty(encoded)) return key;
        byte[] installationKey;
        try
        {
            installationKey = Convert.FromBase64String(encoded);
        }
        catch (FormatException)
        {
            throw InvalidKey();
        }

        if (installationKey.Length < 32) throw InvalidKey();
        return HMACSHA256.HashData(installationKey, key);
    }

    private static InvalidOperationException InvalidKey()
    {
        return new InvalidOperationException(
            "DocumentWrites:ReceiptKey must contain at least 32 base64-encoded bytes.");
    }

    public static byte[] Sign(byte[] key, TransitionCheck check, DeliveryDestination receiver)
    {
        var input = JsonSerializer.SerializeToUtf8Bytes(new object?[]
        {
            // Recheck partial approvals from v1, which also accepted empty responses.
            "OpenKern/check-approval/v2", check.Id,
            check.AttemptId, check.Destination, receiver.Endpoint.AbsoluteUri, receiver.ReceiverIssuer,
            receiver.ReceiverSubject, receiver.BearerToken
        });
        return HMACSHA256.HashData(key, input);
    }
}
