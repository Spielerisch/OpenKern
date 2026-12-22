"""Install, upgrade and restore verified local release archives in disposable Docker staging."""
import argparse
import base64
import hashlib
import importlib
import json
import os
from pathlib import Path
import re
import secrets
import socket
import subprocess
import sys
import tarfile
import tempfile
import time
from uuid import uuid4

sys.dont_write_bytecode = True
oidc = importlib.import_module("verify-oidc-rotation")
STAGING = Path(__file__).resolve().parent / "staging"
REALM = STAGING.parents[1] / "tools/BoardWalkthrough/Keycloak/openkern-realm.json"
ISSUES = "00000000-0000-4000-8000-000000000001"
INVENTORY = "00000000-0000-4000-8000-000000000002"


def unpack(archive, dest):
    archive = archive.resolve()
    matches = re.fullmatch(r"openkern-([a-f0-9]{40})\.tar\.gz", archive.name)
    if not matches:
        raise ValueError(f"Expected a commit-versioned archive, received {archive.name}")
    with archive.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    checksum = archive.with_name(archive.name + ".sha256").read_text().split()
    if checksum != [digest, archive.name]:
        raise ValueError(f"Checksum mismatch: {archive.name}")
    with tarfile.open(archive, "r:gz") as package:
        package.extractall(dest, filter="data")
    commit = (dest / "COMMIT").read_text().strip()
    if commit != matches[1]:
        raise ValueError("Archive name and embedded commit disagree")
    for member in ("OpenKern.dll", "migrations.sql", "examples/issue-tracker.json", "examples/inventory.json",
                   "wwwroot/schemas/workspace-definition.schema.json", "RUN.md"):
        if not (dest / "host" / member).is_file():
            raise ValueError(f"{archive.name} missing {member}")
    print(f"Verified {archive.name}  SHA-256 {digest}", flush=True)
    return commit


def rehearsal(previous, candidate, root):
    old = root / "previous"
    new = root / "candidate"
    baseline = unpack(previous, old)
    release = unpack(candidate, new)
    if baseline == release or not (new / "client/index.html").is_file():
        raise ValueError("Provide two distinct builds and a candidate with a published browser")
    tls = oidc.prepare_certificates(root)
    with socket.socket() as available:
        available.bind(("127.0.0.1", 0))
        port = str(available.getsockname()[1])
    origin = "https://localhost:" + port
    authority = origin + "/realms/openkern"
    env = {**os.environ, "STAGE_ORIGIN": origin, "STAGE_PORT": port, "STAGE_TEMP": str(root),
           "STAGE_HOST": str(new / "host"), "STAGE_DB": "fresh", "BROWSER_USERNAME": "editor"}
    for key in ("POSTGRES_PASSWORD", "WEBHOOK_TOKEN", "BROWSER_PASSWORD"):
        env[key] = secrets.token_urlsafe(32)

    realm = json.loads(REALM.read_text().replace("__browser_origin__", origin))
    # Staging loads the packaged examples with their own group mappings.
    memberships = {
        env["BROWSER_USERNAME"]: ["issue-editors", "inventory-counters"],
        "bootstrap": ["workspace-creators", "issue-editors", "inventory-counters"],
        "reviewer": ["issue-services"],
        "inventory-service": ["inventory-services"],
    }
    realm["groups"] = [{"name": name} for name in sorted(set().union(*memberships.values()))]
    for client in realm["clients"]:
        if "secret" in client:
            name = client["clientId"]
            client["secret"] = secrets.token_urlsafe(32)
            if name in memberships:
                env[name.upper().replace("-", "_") + "_SECRET"] = client["secret"]
    for user in realm["users"]:
        actor = user.get("serviceAccountClientId", user["username"])
        user["groups"] = ["/" + name for name in memberships.get(actor, [])]
        for credential in user.get("credentials", []):
            credential["value"] = (env["BROWSER_PASSWORD"] if user["username"] == env["BROWSER_USERNAME"]
                                   else secrets.token_urlsafe(32))
    (root / "realm.json").write_text(json.dumps(realm))
    (root / "realm.json").chmod(0o644)  # Keycloak reads a single file inside a private temp directory.
    (root / "nginx.conf").write_text((STAGING / "nginx.conf").read_text().replace("STAGE_PORT", port))
    (root / "client-settings.json").write_text(json.dumps({"ApiBaseUrl": "api/", "Oidc": {
        "Authority": authority, "ClientId": "openkern-browser", "ApiScope": "openkern-api"}}))
    public_key = subprocess.check_output(["openssl", "x509", "-in", str(root / "tls/tls.pem"), "-pubkey", "-noout"])
    der = subprocess.check_output(["openssl", "pkey", "-pubin", "-outform", "DER"], input=public_key)
    env["STAGE_SPKI"] = base64.b64encode(hashlib.sha256(der).digest()).decode()
    settings = {"Authentication__Authority": authority, "Authentication__Audience": "openkern-api",
                "WorkspaceCreation__Claim": "groups", "WorkspaceCreation__Value": "workspace-creators",
                "DocumentWrites__ReceiptKey": base64.b64encode(secrets.token_bytes(32)).decode()}
    for ws, example in ((ISSUES, "issue-tracker"), (INVENTORY, "inventory")):
        settings[f"StartupProvisioning__Workspaces__{ws}__DefinitionFile"] = f"examples/{example}.json"
    for ws, name, path in ((ISSUES, "issue-review", "check"), (ISSUES, "issue-reporting", "issue"),
                           (INVENTORY, "inventory-service", "inventory")):
        prefix = f"Destinations__{ws}__{name}__"
        settings[prefix + "Endpoint"] = "http://127.0.0.1:8098/" + path
        settings[prefix + "BearerToken"] = env["WEBHOOK_TOKEN"]
    settings[f"Destinations__{ISSUES}__issue-review__ReceiverSubject"] = "walkthrough-reviewer"
    (root / "api.env").write_text("".join(f"{key}={value}\n" for key, value in settings.items()))

    project = "openkern-stage-" + uuid4().hex[:12]
    compose = ["docker", "compose", "-p", project, "-f", str(STAGING / "compose.yaml")]
    def run(*args, **kwargs):
        return subprocess.run([*compose, *args], env=env, check=True, **kwargs)
    def db(*args, **kwargs):
        return run("exec", "-T", "db", *args, **kwargs)
    def migrate(bundle, database):
        with (bundle / "host/migrations.sql").open("rb") as sql:
            db("psql", "-Xq", "-v", "ON_ERROR_STOP=1", "-U", "postgres", "-d", database, stdin=sql,
               stdout=subprocess.DEVNULL)
    def history(database):
        return db("psql", "-XAt", "-U", "postgres", "-d", database, "-c",
                  'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY 1', stdout=subprocess.PIPE).stdout
    def host(bundle, database):
        env.update(STAGE_HOST=str(bundle / "host"), STAGE_DB=database)
        run("up", "-d", "--no-deps", "--force-recreate", "api")
        oidc.until(lambda: oidc.socket_ready(origin + "/schemas/workspace-definition.schema.json", tls),
                   75, "Packaged API failed to start")
    def smoke(mode, seed=None):
        return run("run", "--rm", "-T", "--no-deps", "smoke", mode, input=seed,
                   stdout=subprocess.PIPE).stdout
    def browser():
        subprocess.run(["node", str(STAGING / "browser.cjs")], env=env, check=True, timeout=150)

    try:
        run("up", "-d", "--wait", "db", "issuer", "web")
        oidc.until(lambda: oidc.socket_ready(authority + "/.well-known/openid-configuration", tls),
                   120, "Keycloak discovery failed")
        for database in ("fresh", "upgrade", "rollback"):
            db("createdb", "-U", "postgres", database)

        migrate(new, "fresh")
        expected = history("fresh")
        host(new, "fresh")
        smoke("exercise", smoke("seed"))
        browser()
        print(f"Clean install passed with {len(expected.splitlines())} migrations.", flush=True)

        migrate(old, "upgrade")
        host(old, "upgrade")
        seed = smoke("seed")
        previous_history = history("upgrade")
        run("stop", "api")
        backup = root / "before-upgrade.dump"
        with backup.open("wb") as stream:
            db("pg_dump", "-Fc", "-U", "postgres", "upgrade", stdout=stream)

        migrate(new, "upgrade")
        migrate(new, "upgrade")
        if history("upgrade") != expected:
            raise RuntimeError("Fresh and upgraded migration histories differ")
        host(new, "upgrade")
        smoke("exercise", seed)
        browser()
        print(f"Upgrade passed from {len(previous_history.splitlines())} to {len(expected.splitlines())} migrations. "
              "Original receipt and audit revision survived.", flush=True)

        run("stop", "api")
        started = time.monotonic()
        with backup.open("rb") as stream:
            db("pg_restore", "--single-transaction", "--exit-on-error", "-U", "postgres", "-d", "rollback", stdin=stream)
        if history("rollback") != previous_history:
            raise RuntimeError("Restored migration history differs from the pre-upgrade state")
        host(old, "rollback")
        smoke("verify", seed)
        print(f"Pre-upgrade backup and previous host verified in {time.monotonic() - started:.1f}s.", flush=True)
    finally:
        run("down", "-v", "--remove-orphans", "--timeout", "5")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("previous", type=Path)
    parser.add_argument("candidate", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="openkern-stage-") as directory:
        rehearsal(args.previous, args.candidate, Path(directory).resolve())
