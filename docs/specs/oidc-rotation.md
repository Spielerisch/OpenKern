# Verify OIDC signing-key rotation

This drill runs the published OpenKern host, Keycloak 26.8.2 and PostgreSQL 18.6 on a dedicated Docker network. A Keycloak service account imports the issue tracker and reads its initial proposal using the installation’s workspace-creation permission. OpenKern discovers its issuer and signing keys over HTTPS using its production JWT bearer configuration. The drill uses a temporary CA trusted inside the two test hosts and by the drill’s HTTP client. [Executable drill](../../scripts/verify-oidc-rotation.py)

## Run from the repository root

Install Docker, Python 3 and OpenSSL. Use an extracted OpenKern release containing the host, both examples and `migrations.sql`. To run the current checkout, build the framework-dependent distribution and generate its SQL first. [Build commands](headless-release.md)

```sh
python3 scripts/verify-oidc-rotation.py OpenKern/bin/Release/headless/publish
```

Docker needs the images `quay.io/keycloak/keycloak:26.8.2`, `postgres:18.6` and `mcr.microsoft.com/dotnet/aspnet:10.0.16-noble`. The drill publishes the IdP’s HTTPS and the applications’ HTTP ports on loopback. It generates a CA, server certificate, realm client secrets and database credentials for each run. It removes its containers, volumes, network and temporary files on normal exit or Ctrl+C. The final check waits for the original token to become unusable and can take about six minutes.

## Read the results

| Observation | What it establishes |
| --- | --- |
| Import returns 201 and preview returns 200. | A token issued by Keycloak authenticates against OpenKern’s configured issuer and audience and exercises its workspace permission. |
| Keycloak generates a higher-priority signing key. Its JWKS contains both keys and newly issued tokens carry the new key ID. The same host accepts both tokens. | The running host can discover the new key without a restart. The drill prints each new-key response during refresh. |
| The old key disappears from the issuer’s JWKS. A newly started host rejects the old token and accepts a new one. | A fresh verifier trusts the currently published keys. |
| The original host continues checking the old token every three seconds. It reports when it first receives 401 relative to the token’s `exp` and verifies a fresh token still works. | This measures the effect of cached keys and token lifetime in the running process. An issuer removing a key does not synchronously revoke all tokens in every verifier’s cache. |
| The running host rejects a token for a different audience and a token issued by a different realm. | The verifier still enforces its configured trust boundary during the rollover. |

The realm issues 30-second access tokens. OpenKern uses the JWT handler’s default five-minute clock skew. For routine rotations, publish the replacement public key while the old key still signs tokens. Allow verifiers to refresh against that overlapping set before switching issuance. [Keycloak server administration guide, “Rotating keys”](https://www.keycloak.org/docs/latest/server_admin/) · [Microsoft’s default clock skew](https://learn.microsoft.com/en-us/dotnet/api/microsoft.identitymodel.tokens.tokenvalidationparameters.defaultclockskew)

For emergency retirement, remove the old key at the issuer and verify that the published JWKS contains the replacement and omits the retired key. Roll every OpenKern instance and any other verifier so each fetches fresh metadata. Before returning each instance to service, check that it accepts a fresh replacement-signed token and rejects a still-valid retired-key test token. The point when one old token expires measures that token’s acceptance window. The signing key can remain cached longer.

The drill exercises client credentials against a local identity provider. Tenant-specific discovery availability, proxies, identity-provider claim mappings and clock synchronization need verification in the target deployment.

## Recorded exercise

On 26 November 2026, both release `39d1e9f` and the updated release `ad4abd2` ran in ASP.NET Core 10.0.14 against Keycloak 26.8.2. In each run import and preview returned 201 and 200. The running host returned 401 on its first request with the new key and 200 on the next, then accepted both keys. After retirement a cold process returned 401 for the old token and 200 for a new token. Both alternate-audience and alternate-realm controls returned 401.

In the updated release the two new-key requests spanned 1.1 seconds. The original process, with zero restarts, returned 200 for the retired-key token through the observation at `exp + 297s`. The next observation returned 401 at `exp + 300s`, and a fresh replacement-signed token still returned 200. The earlier release also first rejected its old token at `exp + 300s`.
