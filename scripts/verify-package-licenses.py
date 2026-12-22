"""Check license metadata for the NuGet binaries restored by the solution."""

import json
from pathlib import Path
import sys
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
REVIEWED_EXPRESSIONS = {"MIT", "Apache-2.0", "BSD-2-Clause", "PostgreSQL"}
# These releases predate NuGet license expressions. Their linked licenses are
# MIT and Apache-2.0 respectively. A new version needs its own review.
REVIEWED_URLS = {
    "planetarium.lrucachenet/1.2.0": "https://github.com/planetarium/LruCacheNet/blob/master/LICENSE",
    "xunit.abstractions/2.0.3": "https://raw.githubusercontent.com/xunit/xunit/master/license.txt",
}


def restored_packages():
    packages = {}
    solution = ET.parse(ROOT / "OpenKern.slnx")
    for project in solution.iter("Project"):
        directory = (ROOT / project.attrib["Path"]).parent
        assets = json.loads((directory / "obj/project.assets.json").read_text())
        folders = [Path(folder) for folder in assets["packageFolders"]]
        paths = {lib["path"] for lib in assets["libraries"].values() if lib["type"] == "package"}
        # SDK runtime packs (including browser WASM) are separate downloads.
        for framework in assets["project"]["frameworks"].values():
            for pack in framework.get("downloadDependencies", []):
                versions = pack["version"].strip("[]").split(",")
                if len({v.strip() for v in versions}) != 1:
                    raise ValueError(f"Expected an exact restored version for {pack}")
                paths.add(f"{pack['name'].lower()}/{versions[0].strip()}")
        for path in paths:
            if path not in packages:
                manifests = (manifest for folder in folders for manifest in (folder / path).glob("*.nuspec"))
                packages[path] = next(manifests, None)
    return packages


def check_license(package, manifest):
    if manifest is None:
        return "missing restored package manifest"
    metadata = ET.parse(manifest).find("{*}metadata")
    license_node = metadata.find("{*}license")
    if license_node is not None:
        if license_node.get("type") == "expression" and license_node.text in REVIEWED_EXPRESSIONS:
            return None
        return f"review {license_node.get('type')} license {license_node.text}"
    url = metadata.findtext("{*}licenseUrl")
    if url and url == REVIEWED_URLS.get(package):
        return None
    return f"review license URL {url or '(missing)'}"


if __name__ == "__main__":
    try:
        packages = restored_packages()
        errors = []
        for package, manifest in sorted(packages.items()):
            problem = check_license(package, manifest)
            if problem:
                errors.append(f"{package}: {problem}")
    except (OSError, ValueError, ET.ParseError) as error:
        sys.exit(f"Could not inspect restored packages. Run dotnet restore OpenKern.slnx first.\n{error}")
    if errors:
        sys.exit("\n".join(errors))
    print(f"Verified licenses for {len(packages)} restored NuGet packages.")
