using System.Net;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;

namespace OpenKern.Client.Configuration;

internal sealed class ApiSession
{
    public bool SignInRequired { get; private set; }
    public event Action? Changed;

    public void SetSignInRequired(bool required)
    {
        if (SignInRequired == required) return;
        SignInRequired = required;
        Changed?.Invoke();
    }
}

internal sealed class ApiSessionHandler(ApiSession session, Uri apiBase) : DelegatingHandler
{
    private readonly Uri _apiBase = apiBase;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri is null || !_apiBase.IsBaseOf(request.RequestUri))
            throw new InvalidOperationException("The workspace API client requires a URL under ApiBaseUrl.");
        if (session.SignInRequired)
            throw new HttpRequestException("Sign in to continue.", null, HttpStatusCode.Unauthorized);

        try
        {
            var response = await base.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized && !ct.IsCancellationRequested)
                session.SetSignInRequired(true);
            return response;
        }
        catch (AccessTokenNotAvailableException ex)
        {
            ct.ThrowIfCancellationRequested();
            session.SetSignInRequired(true);
            throw new HttpRequestException("Sign in to continue.", ex, HttpStatusCode.Unauthorized);
        }
    }
}
