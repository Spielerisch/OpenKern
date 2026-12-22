#!/usr/bin/env python3
"""Exercise a published OpenKern release with Keycloak discovery, JWKS rotation and PostgreSQL."""
import argparse
import base64
import contextlib
import json
import os
from pathlib import Path
import secrets
import ssl
import subprocess
import tempfile
import time
from urllib import error, parse, request
from uuid import uuid4


ISSUER = "https://issuer:8443"
REALM = "openkern"
AUDIENCE = "openkern-api"
CLIENT = "drill-client"
KEYCLOAK = "quay.io/keycloak/keycloak:26.8.2"
POSTGRES = "postgres:18.6"
RUNTIME = "mcr.microsoft.com/dotnet/aspnet:10.0.16-noble"


def command(*args, data=None, env=None):
    return subprocess.run(args, input=data, env=env, check=True, stdout=subprocess.PIPE).stdout.decode().strip()


def require(condition, detail):
    if not condition:
        raise RuntimeError(detail)


def until(operation, seconds, detail, interval=1):
    deadline = time.monotonic() + seconds
    while True:
        result = operation()
        if result:
            return result
        if time.monotonic() >= deadline:
            raise RuntimeError(detail)
        time.sleep(interval)


def http(url, *, method="GET", token=None, body=None, form=None, tls=None):
    headers = {}
    data = None
    if token:
        headers["Authorization"] = "Bearer " + token
    if body is not None:
        headers["Content-Type"] = "application/json"
        data = json.dumps(body).encode()
    if form is not None:
        headers["Content-Type"] = "application/x-www-form-urlencoded"
        data = parse.urlencode(form).encode()
    req = request.Request(url, headers=headers, data=data, method=method)
    # All traffic from the driver is loopback, independent of workstation proxy settings.
    opener = request.build_opener(request.ProxyHandler({}), request.HTTPSHandler(context=tls))
    try:
        with opener.open(req, timeout=10) as response:
            content = response.read()
            return response.status, json.loads(content) if content else None
    except error.HTTPError as exc:
        return exc.code, None


def expect(status, response):
    actual, value = response
    require(actual == status, f"Expected HTTP {status}, received {actual}")
    return value


def socket_ready(url, tls=None):
    try:
        return http(url, tls=tls)[0] == 200
    except (error.URLError, ConnectionError, TimeoutError):
        return False


def prepare_certificates(root):
    tls = root / "tls"
    tls.mkdir()
    tls.chmod(0o755)
    ca_conf = root / "ca.conf"
    ca_conf.write_text("[req]\ndistinguished_name=dn\nx509_extensions=ca\n[dn]\n[ca]\n"
                       "basicConstraints=critical,CA:TRUE\nkeyUsage=critical,keyCertSign,cRLSign\n"
                       "subjectKeyIdentifier=hash\n")
    server_conf = root / "server.conf"
    server_conf.write_text("basicConstraints=critical,CA:FALSE\nkeyUsage=critical,digitalSignature,keyEncipherment\n"
                           "extendedKeyUsage=serverAuth\nsubjectAltName=DNS:issuer,DNS:localhost,IP:127.0.0.1\n"
                           "subjectKeyIdentifier=hash\nauthorityKeyIdentifier=keyid:always\n")
    def openssl(*args):
        subprocess.run(["openssl", *map(str, args)], check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "2", "-subj", "/CN=OpenKern drill CA",
            "-config", ca_conf, "-keyout", root / "ca.key", "-out", root / "ca.pem")
    openssl("req", "-new", "-newkey", "rsa:2048", "-nodes", "-subj", "/CN=issuer",
            "-keyout", tls / "tls.key", "-out", root / "issuer.csr")
    openssl("x509", "-req", "-in", root / "issuer.csr", "-CA", root / "ca.pem", "-CAkey", root / "ca.key",
            "-CAcreateserial", "-days", "2", "-extfile", server_conf, "-out", tls / "tls.pem")
    # Keycloak's unprivileged container user reads this file through a read-only bind mount.
    # The outer temporary directory is private and the issuing CA key stays outside that mount.
    for mounted in (tls / "tls.key", tls / "tls.pem", root / "ca.pem"):
        mounted.chmod(0o644)
    return ssl.create_default_context(cafile=str(root / "ca.pem"))


def client(name, audience, secret):
    return {"clientId": name, "secret": secret, "enabled": True, "protocol": "openid-connect",
            "serviceAccountsEnabled": True, "standardFlowEnabled": False, "publicClient": False,
            "protocolMappers": [{"name": "api audience", "protocol": "openid-connect", "protocolMapper": "oidc-audience-mapper",
                                 "config": {"included.custom.audience": audience, "access.token.claim": "true"}}]}


def jwt_part(token, index):
    part = token.split(".")[index]
    return json.loads(base64.urlsafe_b64decode(part + "=" * (-len(part) % 4)))


def drill(bundle, root, cleanup):
    tls = prepare_certificates(root)
    admin_pass, client_secret, db_pass = (secrets.token_urlsafe(32) for _ in range(3))
    realm_import = root / "realms"
    realm_import.mkdir()
    realm_import.chmod(0o755)
    for realm in (REALM, "other"):
        clients = [client(CLIENT, AUDIENCE, client_secret), client("other-client", "other-audience", client_secret)]
        path = realm_import / (realm + "-realm.json")
        path.write_text(json.dumps({"realm": realm, "enabled": True, "accessTokenLifespan": 30, "clients": clients}))
        path.chmod(0o644)

    network = "openkern-rotation-" + uuid4().hex[:12]
    command("docker", "network", "create", network)
    cleanup.callback(command, "docker", "network", "rm", network)

    def start(alias, image, settings, options=(), args=()):
        name = network + "-" + alias
        flags = [item for key in settings for item in ("-e", key)]
        container = command("docker", "run", "-d", "--name", name, "--network", network, "--network-alias", alias,
                            *flags, *options, image, *args, env={**os.environ, **settings})
        cleanup.callback(command, "docker", "rm", "-f", "-v", container)
        return container

    def port(container, internal):
        binding = command("docker", "port", container, str(internal) + "/tcp").splitlines()[0]
        require(binding.startswith("127.0.0.1:"), "Expected a loopback-only published port")
        return binding.split(":")[-1]

    db = start("pg", POSTGRES, {"POSTGRES_PASSWORD": db_pass}, options=("--tmpfs", "/var/lib/postgresql"))
    issuer = start("issuer", KEYCLOAK, {"KC_BOOTSTRAP_ADMIN_USERNAME": "drill-admin", "KC_BOOTSTRAP_ADMIN_PASSWORD": admin_pass},
                   options=("-p", "127.0.0.1::8443", "-v", f"{root}/tls:/tls:ro",
                            "-v", f"{realm_import}:/opt/keycloak/data/import:ro"),
                   args=("start-dev", "--hostname=" + ISSUER, "--http-enabled=false", "--https-certificate-file=/tls/tls.pem",
                         "--https-certificate-key-file=/tls/tls.key", "--import-realm"))
    base = "https://127.0.0.1:" + port(issuer, 8443)
    discovery_url = base + "/realms/" + REALM + "/.well-known/openid-configuration"
    until(lambda: socket_ready(discovery_url, tls), 180, "Keycloak discovery did not become ready")
    discovery = expect(200, http(discovery_url, tls=tls))
    authority = ISSUER + "/realms/" + REALM
    require(discovery["issuer"] == authority, "Unexpected discovery issuer")
    jwks = discovery["jwks_uri"]
    require(jwks.startswith(authority + "/"), "Discovery advertised an unexpected JWKS URI")
    def keys():
        payload = expect(200, http(base + parse.urlparse(jwks).path, tls=tls))
        return {key["kid"] for key in payload["keys"] if key.get("use") == "sig"}
    def postgres_ready():
        return subprocess.run(["docker", "exec", db, "pg_isready", "-h", "127.0.0.1", "-U", "postgres"],
                              stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL).returncode == 0
    until(postgres_ready, 60, "PostgreSQL did not finish initialization")
    command("docker", "exec", "-i", db, "psql", "-X", "-q", "-v", "ON_ERROR_STOP=1", "-U", "postgres",
            data=(bundle / "migrations.sql").read_bytes())

    settings = {"ASPNETCORE_ENVIRONMENT": "Production", "ASPNETCORE_URLS": "http://+:8080",
                "Authentication__Authority": authority, "Authentication__Audience": AUDIENCE,
                "WorkspaceCreation__Claim": "azp", "WorkspaceCreation__Value": CLIENT, "WorkflowDelivery__Enabled": "false",
                "ConnectionStrings__OpenKern": f"Host=pg;Database=postgres;Username=postgres;Password={db_pass}",
                "SSL_CERT_FILE": "/drill/ca.pem", "NO_PROXY": "issuer,pg,localhost,127.0.0.1"}
    def api_host(alias):
        container = start(alias, RUNTIME, settings, options=("-p", "127.0.0.1::8080", "-v", f"{bundle}:/app:ro",
                          "-v", f"{root}/ca.pem:/drill/ca.pem:ro", "-w", "/app"), args=("dotnet", "OpenKern.dll"))
        api = "http://127.0.0.1:" + port(container, 8080)
        until(lambda: socket_ready(api + "/schemas/workspace-definition.schema.json"), 45, "OpenKern did not start")
        return api

    warm = api_host("warm")
    def get_token(realm=REALM, name=CLIENT):
        return expect(200, http(base + f"/realms/{realm}/protocol/openid-connect/token", method="POST", tls=tls,
                                form={"grant_type": "client_credentials", "client_id": name, "client_secret": client_secret}))["access_token"]
    old = get_token()
    old_kid = jwt_part(old, 0)["kid"]
    require(old_kid in keys(), "Original signing key absent from discovery")
    initial = expect(201, http(warm + "/api/workspaces", method="POST", token=old,
                               body=json.loads((bundle / "examples/issue-tracker.json").read_text())))
    proposal = f"/api/workspaces/{initial['workspaceId']}/proposals/{initial['proposalId']}"
    def check(api, token):
        return http(api + proposal, token=token)[0]
    require(check(warm, old) == 200, "Initial authenticated preview failed")
    print("Original key: import 201 and authenticated preview 200", flush=True)

    def admin(method, path, body=None):
        token = expect(200, http(base + "/realms/master/protocol/openid-connect/token", method="POST", tls=tls,
                                 form={"grant_type": "password", "client_id": "admin-cli",
                                       "username": "drill-admin", "password": admin_pass}))["access_token"]
        return http(base + "/admin/realms/" + REALM + path, method=method, token=token, tls=tls, body=body)
    realm_id = expect(200, admin("GET", ""))["id"]
    old_provider = next(key["providerId"] for key in expect(200, admin("GET", "/keys"))["keys"] if key["kid"] == old_kid)
    expect(201, admin("POST", "/components", {"name": "rotation-key", "parentId": realm_id,
                      "providerId": "rsa-generated", "providerType": "org.keycloak.keys.KeyProvider",
                      "config": {"priority": ["200"], "enabled": ["true"], "active": ["true"], "algorithm": ["RS256"]}}))
    new = get_token()
    new_kid = jwt_part(new, 0)["kid"]
    require(old_kid != new_kid and {old_kid, new_kid} <= keys(), "Expected two distinct signing keys in JWKS")
    statuses = []
    first_request = time.monotonic()
    def accepted_new_key():
        status = check(warm, new)
        statuses.append(status)
        require(status in (200, 401), f"Unexpected rollover response {status}")
        return status == 200
    until(accepted_new_key, 90, "Running host did not discover the new signing key")
    require(check(warm, old) == 200, "The overlapping old key was refused")
    print(f"Overlap: running host accepted both keys. New-key HTTP observations: {statuses} "
          f"over {time.monotonic() - first_request:.1f}s.", flush=True)

    old_component = expect(200, admin("GET", "/components/" + old_provider))
    old_component["config"].update({"active": ["false"], "enabled": ["false"]})
    expect(204, admin("PUT", "/components/" + old_provider, old_component))
    require(old_kid not in keys() and new_kid in keys(), "Retired key still published or new key absent")
    warm_old = check(warm, old)
    require(warm_old in (200, 401), f"Unexpected cached-token response {warm_old}")
    cold = api_host("cold")
    require(check(cold, old) == 401 and check(cold, get_token()) == 200 and check(warm, get_token()) == 200,
            "Unexpected cold or warm authentication after publication of the new key set")
    require(check(warm, get_token(name="other-client")) == 401 and check(warm, get_token(realm="other")) == 401,
            "Wrong audience or alternate realm token was accepted")
    print(f"Old key retired: warm old-token HTTP {warm_old}, cold old-token 401; new-key previews 200 on both hosts. "
          "Wrong audience and alternate issuer 401.", flush=True)

    # Keep the original process and Keycloak configuration. Exercise the actual JWT lifetime and clock skew.
    claims = jwt_part(old, 1)
    expires = claims["exp"]
    last_accepted = None
    def retired_token_refused():
        nonlocal last_accepted
        status = check(warm, old)
        require(status in (200, 401), f"Unexpected retired-token response {status}")
        if status == 200:
            last_accepted = int(time.time() - expires)
        return status == 401
    deadline = max(1, expires + 360 - time.time())
    until(retired_token_refused, deadline, "Old access token remained usable past expiry and skew", interval=3)
    require(check(warm, get_token()) == 200, "Fresh token failed after expiry check")
    print(f"Token lifetime {expires - claims['iat']}s; last observed warm 200 relative to exp: {last_accepted}s; "
          f"warm 401 at {int(time.time() - expires):+d}s relative to exp. Fresh token 200.", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path, help="extracted release containing OpenKern.dll, migrations.sql and examples")
    bundle = parser.parse_args().bundle.resolve()
    for member in ("OpenKern.dll", "migrations.sql", "examples/issue-tracker.json"):
        require((bundle / member).is_file(), f"Release bundle missing {member}")
    with tempfile.TemporaryDirectory(prefix="openkern-oidc-") as tmp, contextlib.ExitStack() as cleanup:
        drill(bundle, Path(tmp), cleanup)
