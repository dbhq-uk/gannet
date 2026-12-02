#!/usr/bin/env python3
"""Writes docs/licence-inventory.json and THIRD-PARTY-NOTICES.md from the restored NuGet graph.

Run `dotnet restore Gannet.slnx` first, then `python3 -I scripts/licence-inventory.py` from the repository root.
It reads obj/project.assets.json of every project under src/ (production code, transitive packages included) and each
package's .nuspec in the NuGet cache. Framework packages (Microsoft.NETCore.App, Microsoft.AspNetCore.App) are left out.
"""
import glob
import json
import os
import re
import sys
import xml.etree.ElementTree as ET

ROOT = os.getcwd()
CACHE = os.environ.get("NUGET_PACKAGES") or os.path.expanduser("~/.nuget/packages")
FRAMEWORK = ("Microsoft.NETCore.App", "Microsoft.AspNetCore.App")
NOTICE_LICENCES = ("Apache-2.0", "BSD-2-Clause", "BSD-3-Clause")


def direct_names():
    names = set()
    for proj in glob.glob(os.path.join(ROOT, "src", "*", "*.csproj")):
        names.update(m.lower() for m in re.findall(r'<PackageReference\s+Include="([^"]+)"', open(proj).read()))
    return names


def main():
    direct = direct_names()
    packages = {}
    assets = sorted(glob.glob(os.path.join(ROOT, "src", "*", "obj", "project.assets.json")))
    if not assets:
        sys.exit("No obj/project.assets.json under src/; run dotnet restore Gannet.slnx first.")
    for f in assets:
        for key, lib in json.load(open(f))["libraries"].items():
            if lib["type"] == "package":
                packages[key] = lib["path"]

    entries, copyrights = [], {}
    for key in sorted(packages, key=str.lower):
        name, version = key.split("/")
        if name.startswith(FRAMEWORK):
            continue
        nuspec = glob.glob(os.path.join(CACHE, packages[key], "*.nuspec"))[0]
        meta = ET.parse(nuspec).getroot().find("{*}metadata")

        def text(tag):
            node = meta.find("{*}" + tag)
            return node.text.strip() if node is not None and node.text else None

        lic = meta.find("{*}license")
        if lic is not None and lic.get("type") == "expression":
            spdx = lic.text.strip()
        elif lic is not None and lic.get("type") == "file":
            head = open(os.path.join(CACHE, packages[key], lic.text.strip())).read(400).lower()
            spdx = "MIT" if "mit license" in head else sys.exit(f"{key}: unknown licence file; set its SPDX id by hand")
        else:
            sys.exit(f"{key}: no licence expression; set its SPDX id by hand")
        repo = meta.find("{*}repository")
        source = (repo.get("url") if repo is not None and repo.get("url") else None) or text("projectUrl") \
            or f"https://www.nuget.org/packages/{name}/{version}"
        source = re.sub(r"\.git$", "", source)
        entries.append({"package": name, "version": version, "licence": spdx, "source": source,
                        "relationship": "direct" if name.lower() in direct else "transitive"})
        copyrights[key] = text("copyright")

    with open(os.path.join(ROOT, "docs", "licence-inventory.json"), "w") as out:
        json.dump(entries, out, indent=2)
        out.write("\n")

    lines = [
        "# Third-party notices",
        "",
        "gannet is MIT licensed (`LICENSE`). It uses the packages below, whose licences ask for a notice. Every",
        "package, whatever its licence, is listed in `docs/licence-inventory.json`, which",
        "`scripts/licence-inventory.py` writes from the restored package graph and this file from it. The Apache-2.0",
        "licence is at https://www.apache.org/licenses/LICENSE-2.0 and each package's own licence is in its package.",
        "",
    ]
    for lic in NOTICE_LICENCES:
        group = [e for e in entries if e["licence"] == lic]
        if not group:
            continue
        lines += [f"## {lic}", ""]
        for e in group:
            note = copyrights[f"{e['package']}/{e['version']}"]
            lines.append(f"- {e['package']} {e['version']} ({e['source']})" + (f": {note}" if note else ""))
        lines.append("")
    with open(os.path.join(ROOT, "THIRD-PARTY-NOTICES.md"), "w") as out:
        out.write("\n".join(lines))


main()
