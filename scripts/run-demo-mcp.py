"""Start the Release build of OpenKern.Mcp against a running local BoardWalkthrough."""
import argparse
import os
from pathlib import Path
import sys

from local_demo import APP, get_json, local_browser, public_client_login


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("user", choices=("reader", "editor", "workspace-admin"))
    parser.add_argument("--allow-document-writes", action="store_true")
    parser.add_argument("--allow-proposals", action="store_true")
    args = parser.parse_args()
    dll = Path(__file__).resolve().parents[1] / "OpenKern.Mcp/bin/Release/net10.0/OpenKern.Mcp.dll"
    if not dll.is_file():
        sys.exit("Build the server first with dotnet build OpenKern.Mcp -c Release.")
    try:
        browser = local_browser()
        settings = get_json(browser, APP + "/appsettings.json")["oidc"]
        token = public_client_login(browser, settings, args.user)
    except (OSError, ValueError, KeyError, TypeError, RuntimeError):
        sys.exit("Demo sign-in failed. Wait for Demo ready and check OPENKERN_WALKTHROUGH_PORT.")

    # Replace the launcher. No tokens on disk, in arguments or on either protocol stream.
    env = {k: v for k, v in os.environ.items() if not k.lower().startswith("openkern__")}
    env.update(OpenKern__BaseUrl=APP, OpenKern__AccessToken=token,
               OpenKern__AllowDocumentWrites=str(args.allow_document_writes),
               OpenKern__AllowProposals=str(args.allow_proposals))
    try:
        os.execvpe("dotnet", ["dotnet", str(dll)], env)
    except (OSError, ValueError, TypeError):
        sys.exit("Could not start OpenKern.Mcp. Check dotnet on the client's PATH.")


if __name__ == "__main__":
    main()
