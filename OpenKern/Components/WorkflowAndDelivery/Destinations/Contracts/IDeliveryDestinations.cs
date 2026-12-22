namespace OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;

internal sealed record DeliveryDestination(
    Uri Endpoint,
    string? ReceiverSubject,
    string? ReceiverIssuer,
    string? BearerToken)
{
    public bool Matches(DeliveryDestination? other)
    {
        return other is not null && Endpoint.AbsoluteUri == other.Endpoint.AbsoluteUri
                                 && ReceiverSubject == other.ReceiverSubject &&
                                 ReceiverIssuer == other.ReceiverIssuer && BearerToken == other.BearerToken;
    }

    public override string ToString()
    {
        return nameof(DeliveryDestination);
    }
}

internal interface IDeliveryDestinations
{
    Task<DeliveryDestination?> ResolveAsync(Guid workspaceId, string name, CancellationToken ct);
}