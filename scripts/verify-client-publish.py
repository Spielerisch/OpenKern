"""Check the restored project graph and the files actually published to the browser."""

import argparse
import json
from pathlib import Path
import re
import sys


ROOT = Path(__file__).resolve().parents[1]
APP_ASSEMBLIES = {"OpenKern.Client", "OpenKern.Shared"}
SERVER_LIBRARIES = (
    "Npgsql", "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore.Authentication.JwtBearer",
    "Microsoft.AspNetCore.Mvc", "Microsoft.AspNetCore.TestHost", "Microsoft.AspNetCore.OpenApi",
    "Microsoft.OpenApi", "Testcontainers", "JsonSchema.Net",
)


def server_library(name):
    return any(name == prefix or name.startswith(prefix + ".") for prefix in SERVER_LIBRARIES)


def check_graph():
    errors = []
    for project in sorted(APP_ASSEMBLIES):
        assets = json.loads((ROOT / project / "obj/project.assets.json").read_text())
        libraries = assets["libraries"]
        projects = {key.split("/")[0] for key, value in libraries.items() if value["type"] == "project"}
        expected = {"OpenKern.Shared"} if project == "OpenKern.Client" else set()
        if projects != expected:
            errors.append(f"{project} references {sorted(projects)}, expected {sorted(expected)}")
        for key in libraries:
            if server_library(key.split("/")[0]):
                errors.append(f"{project} includes server dependency {key}")
        if project == "OpenKern.Shared":
            for framework in assets["project"]["frameworks"].values():
                if framework.get("dependencies") or set(framework["frameworkReferences"]) != {"Microsoft.NETCore.App"}:
                    errors.append("OpenKern.Shared must use only the .NET base libraries")
    return errors


def check_publish(wwwroot):
    errors = []
    found = set()
    for path in wwwroot.rglob("*"):
        # The WASM SDK adds a ten-character content fingerprint and publishes compressed copies.
        match = re.fullmatch(r"(.+?)" r"(?:\.[a-z0-9]{10})?\.(?:dll|wasm|pdb)(?:\.(?:br|gz))?", path.name)
        if not match:
            continue
        name = match[1]
        if name == "OpenKern.Client.resources" and path.parent == wwwroot / "_framework" / "de":
            continue
        if name == "OpenKern" or name.startswith("OpenKern."):
            if name not in APP_ASSEMBLIES:
                errors.append(f"Unexpected application binary {path.relative_to(wwwroot)}")
            elif path.parent == wwwroot / "_framework" and path.suffix in {".dll", ".wasm"}:
                found.add(name)
        elif server_library(name):
            errors.append(f"Server binary {path.relative_to(wwwroot)}")
    if found != APP_ASSEMBLIES or not (wwwroot / "index.html").is_file():
        errors.append("Expected a published WASM wwwroot with the client and shared assemblies")
    return errors


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("wwwroot", type=Path, help="published client wwwroot")
    args = parser.parse_args()
    errors = check_graph() + check_publish(args.wwwroot)
    if errors:
        sys.exit("\n".join(errors))
    print("Browser bundle verified. Application assemblies: " + ", ".join(sorted(APP_ASSEMBLIES)))
