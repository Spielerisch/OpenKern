using System.Text.Json.Serialization;

namespace OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;

public sealed record DestinationConnection(string Name, string? Endpoint, string? ReceiverSubject,
    string? ReceiverIssuer, bool HasToken, bool Customized, Guid? Revision)
{
    public override string ToString() => nameof(DestinationConnection);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveConnection(string Name, Guid? ExpectedRevision, string Endpoint,
    string? ReceiverSubject, string? ReceiverIssuer, string TokenAction, string? Token)
{
    public override string ToString() => nameof(SaveConnection);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResetConnection(string Name, Guid ExpectedRevision);
