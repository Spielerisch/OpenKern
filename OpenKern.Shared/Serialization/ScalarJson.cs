using System.Text.Json.Serialization;

namespace OpenKern.Serialization;

[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(DateOnly))]
[JsonSerializable(typeof(Guid))]
[JsonSerializable(typeof(Guid[]))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(decimal))]
internal partial class ScalarJson : JsonSerializerContext;