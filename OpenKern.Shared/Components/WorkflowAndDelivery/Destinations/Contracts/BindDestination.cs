using System.Text.Json.Serialization;

namespace OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BindDestination(string Name, string TargetProfile);

public sealed record BoundDestination(string Name, string? TargetProfile, bool Configured);