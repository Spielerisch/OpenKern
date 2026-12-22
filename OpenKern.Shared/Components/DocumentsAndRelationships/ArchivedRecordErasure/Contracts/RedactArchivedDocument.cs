using System.Text.Json.Serialization;

namespace OpenKern.Components.DocumentsAndRelationships.ArchivedRecordErasure.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RedactArchivedDocument([property: JsonRequired] string FieldId, long? ExpectedRevision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeleteArchivedDocument(long? ExpectedRevision);