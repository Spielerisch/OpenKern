using System.Security.Cryptography;
using System.Text.Json;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

internal static class ProposalRevision
{
    internal static string Token(ProposalCandidate proposal, int? activeVersion)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            proposal.Id, activeVersion, proposal.BaseVersion, proposal.AppliedVersion, proposal.Definition,
            proposal.StoredMappings
        });
        // Preserve the revision of proposals reviewed before field backfills were introduced.
        if (proposal.StoredBackfills is { } backfills)
            payload = [.. payload, .. JsonSerializer.SerializeToUtf8Bytes(backfills)];
        return Convert.ToHexString(SHA256.HashData(payload));
    }

    // Called after authorization, within the serializable write. A database retry checks the header again.
    internal static void Check(IHttpContextAccessor http, ProposalCandidate proposal, int? activeVersion)
    {
        var expected = http.HttpContext?.Request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(expected))
            throw new WorkspaceProblemException(428, "proposal_revision_required",
                "Review the proposal and send its quoted revision in If-Match.");
        if (expected != $"\"{Token(proposal, activeVersion)}\"")
            throw new WorkspaceProblemException(412, "proposal_changed",
                "The proposal or active definition changed. Reopen the review.");
    }
}
