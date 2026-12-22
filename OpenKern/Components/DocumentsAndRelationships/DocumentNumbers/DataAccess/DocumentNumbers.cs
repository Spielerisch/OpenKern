using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.DocumentsAndRelationships.DocumentNumbers.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentNumbers.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentNumbers.DataAccess;

internal sealed class DocumentNumbers(OpenKernDbContext db) : IDocumentNumbers
{
    public async Task<string> IssueAsync(Guid workspaceId, string type, string prefix, CancellationToken ct)
    {
        // Start at this type's next sequence. Other types (even with a different
        // prefix) can reserve a candidate string, but do not advance this sequence.
        var sequence = await db.Database.SqlQuery<long>($"""
                                                         WITH RECURSIVE candidates(n) AS (
                                                             SELECT COALESCE(MAX(sequence), 0) + 1 FROM document_numbers
                                                             WHERE workspace_id = {workspaceId} AND type_id = {type}
                                                             UNION ALL
                                                             SELECT c.n + 1 FROM candidates AS c
                                                             JOIN document_numbers AS used ON used.workspace_id = {workspaceId}
                                                                 AND used.number = {prefix} || c.n::text
                                                         )
                                                         SELECT MAX(n) AS "Value" FROM candidates
                                                         """).SingleAsync(ct);
        var number = prefix + sequence.ToString(CultureInfo.InvariantCulture);

        db.Add(new IssuedNumber
        {
            WorkspaceId = workspaceId, TypeId = type, Prefix = prefix, Sequence = sequence, Number = number
        });
        return number;
    }
}