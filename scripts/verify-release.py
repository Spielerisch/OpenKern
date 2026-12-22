"""Check the staged distribution before the release builder archives it."""

import json
from pathlib import Path
import sys


TEST_LIBRARIES = ("Mono.Cecil", "OpenKern.Tests", "Testcontainers", "xunit",
                  "Microsoft.AspNetCore.TestHost", "Microsoft.NET.Test.Sdk", "Microsoft.TestPlatform")


def test_library(name):
    return any(name == prefix or name.startswith(prefix + ".") for prefix in TEST_LIBRARIES)


def verify(bundle):
    # Portable PDBs may store directory segments separately. Look for the
    # unique temporary directory name, including in linker-generated paths.
    markers = [bundle.parent.name.encode(encoding) for encoding in ("utf-8", "utf-16le")]
    for path in bundle.rglob("*"):
        if not path.is_file():
            continue
        if test_library(path.name):
            yield f"Test dependency in {path.relative_to(bundle)}"
        data = path.read_bytes()
        if any(marker in data for marker in markers):
            yield f"Local build path in {path.relative_to(bundle)}"
    deps = json.loads((bundle / "host/OpenKern.deps.json").read_text())
    for key in deps["libraries"]:
        if test_library(key.split("/")[0]):
            yield f"Test dependency in host manifest: {key}"


if __name__ == "__main__":
    errors = list(verify(Path(sys.argv[1]).resolve()))
    if errors:
        sys.exit("\n".join(errors))
    print("Release checked for temporary build paths and test dependencies.")
