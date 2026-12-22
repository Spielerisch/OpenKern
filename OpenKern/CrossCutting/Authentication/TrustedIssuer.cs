using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace OpenKern.CrossCutting.Authentication;

internal static class TrustedIssuer
{
    private static readonly TimeSpan DiscoveryWait = TimeSpan.FromSeconds(15);

    public static async Task<string> ReadAsync(JwtBearerOptions options, CancellationToken ct)
    {
        // Use the bearer handler's cached discovery document. An authority URL may be an alias for its issuer.
        if (options.ConfigurationManager is not { } metadata) throw new IssuerMetadataUnavailableException();
        try
        {
            var configuration = await metadata.GetConfigurationAsync(ct).WaitAsync(DiscoveryWait, ct);
            return !string.IsNullOrWhiteSpace(configuration?.Issuer)
                ? configuration.Issuer
                : throw new IssuerMetadataUnavailableException();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
                                   ex is InvalidOperationException or IOException or HttpRequestException
                                       or TimeoutException or OperationCanceledException)
        {
            throw new IssuerMetadataUnavailableException(ex);
        }
    }
}

internal sealed class IssuerMetadataUnavailableException(Exception? inner = null)
    : Exception("The trusted issuer metadata is unavailable.", inner);