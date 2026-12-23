using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Mcp;

internal sealed record NoArguments;
internal sealed record Workspace(Guid WorkspaceId);
internal sealed record Document(Guid WorkspaceId, Guid DocumentId);
internal sealed record History(Guid WorkspaceId, Guid DocumentId, long? Before = null, int Limit = 5);
internal sealed record Incoming(Guid WorkspaceId, Guid DocumentId, string? OwnerType = null, string? Field = null,
    int Offset = 0, int Limit = 10);
internal sealed record DescribeType(Guid WorkspaceId, string TypeId, bool ForCreate = false,
    Dictionary<string, JsonElement>? Fields = null);
internal sealed record Query(Guid WorkspaceId, string? TypeId = null, string? ViewId = null, string[]? Columns = null,
    ViewSort? Sort = null, ViewFilter? Filter = null, string? Text = null, int Offset = 0, int Limit = 10);
internal sealed record Create(Guid WorkspaceId, string TypeId, Dictionary<string, JsonElement> Fields, Guid RequestId);
internal sealed record Update(Guid WorkspaceId, Guid DocumentId, long ExpectedRevision,
    Dictionary<string, JsonElement> Fields, Guid RequestId);
internal sealed record TransitionRequest(Guid WorkspaceId, Guid DocumentId, long ExpectedRevision, string Transition,
    Guid RequestId, Dictionary<string, JsonElement>? Fields = null);
internal sealed record Change(Guid WorkspaceId, int BaseVersion, Dictionary<string, JsonElement> Definition);
