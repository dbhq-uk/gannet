#!/usr/bin/env python3
"""Writes docs/licence-inventory.json, THIRD-PARTY-NOTICES.md and licences/ from the restored NuGet graph.

Run `dotnet restore Gannet.slnx` first, then `python3 -I scripts/licence-inventory.py` from the repository root.
Add `--fetch` to download a missing upstream licence (see below); without it the script never touches the network.
It reads obj/project.assets.json of every project under src/ (production code, transitive packages included) and each
package's .nuspec in the NuGet cache. Framework packages (Microsoft.NETCore.App, Microsoft.AspNetCore.App) are left out.
licences/ holds the licence text for every licence that asks for a notice (Apache-2.0 once, MIT once, each BSD package
with its own text). Attribution is taken only from a genuine copyright statement (a line that starts with "Copyright",
"(c)" or the copyright sign and carries a year or a holder; never an Apache clause label or a template), verbatim,
from the LICENSE or NOTICE file a package ships. Where an MIT or BSD package ships no copyright line, it comes from the
LICENSE of the package's own repository at the commit (or version tag) its nuspec names. That file is fetched once with
`--fetch`, saved as licences/packages/upstream-<owner>-<repo>-<commit>.txt with its source URL on the first lines, and
committed; later runs read the saved copy. Generation fails when an MIT or BSD package still has no copyright line.
It also holds a copy of every LICENSE or NOTICE file the packages themselves ship.
Each inventory entry lists its files under "licenceFiles".
"""
import hashlib
import shutil
import glob
import json
import os
import re
import subprocess
import sys
import urllib.request
import xml.etree.ElementTree as ET

ROOT = os.getcwd()
CACHE = os.environ.get("NUGET_PACKAGES") or os.path.expanduser("~/.nuget/packages")
FRAMEWORK = ("Microsoft.NETCore.App", "Microsoft.AspNetCore.App")
NOTICE_LICENCES = ("Apache-2.0", "BSD-2-Clause", "BSD-3-Clause", "MIT")
PACKAGE_FILE_PREFIXES = ("LICENSE", "LICENCE", "NOTICE", "COPYING", "THIRD-PARTY-NOTICES")
# Attribution comes only from these files; THIRD-PARTY-NOTICES lists other projects' copyrights, not the package's own.
ATTRIBUTION_PREFIXES = ("LICENSE", "LICENCE", "NOTICE", "COPYING")
UPSTREAM_PREFIX = "upstream-"
UPSTREAM_NAMES = ("LICENSE", "LICENSE.txt", "LICENSE.md", "LICENSE.TXT", "LICENSE.rst", "license.txt", "License.txt", "COPYING")
_MARK = re.compile(r"^(Copyright|\(c\)|\u00a9)")
_YEAR = re.compile(r"\b(19|20)\d\d\b")


def is_copyright_statement(line):
    """True for a genuine copyright statement: it starts with Copyright, (c) or the copyright sign and carries a year
    or a holder. Apache clause labels such as "(c) You must retain ..." and templates such as "Copyright [yyyy] [name
    of copyright owner]" are not statements."""
    line = line.strip()
    if not _MARK.match(line) or "[" in line or "<" in line:
        return False
    if _YEAR.search(line):
        return True
    # No year: only a line that starts with the word Copyright may name a holder alone (".NET Foundation and Contributors").
    rest = re.sub(r"^Copyright\b(\s*(\(c\)|\u00a9))?[\s:]*", "", line)
    return line.startswith("Copyright") and len(rest) > 1 and not rest.lower().startswith(("notice", "holder"))
# The standard texts (https://spdx.org/licenses/). The Apache-2.0 text is read from a package that ships it.
MIT_TERMS = """Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
"""
BSD_2 = """Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.
"""
BSD_3 = BSD_2 + """
3. Neither the name of {holder} nor the names of its contributors may be used
   to endorse or promote products derived from this software without specific
   prior written permission.
"""
BSD_END = """
THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
"""


def direct_names():
    names = set()
    for proj in glob.glob(os.path.join(ROOT, "src", "*", "*.csproj")):
        names.update(m.lower() for m in re.findall(r'<PackageReference\s+Include="([^"]+)"', open(proj).read()))
    return names


def holder_of(lines):
    if not lines:
        return "the copyright holder"
    line = lines[0]
    return re.sub(r"^(copyright|\(c\)|\u00a9|[\s,]|\d{4}(\s*-\s*\d{4})?)+", "", line, flags=re.I).strip(" .") or line


def shipped_copyright_lines(pkg_path):
    """The copyright lines a package's own LICENSE or NOTICE file carries, verbatim. Never built from metadata."""
    found = []
    for name in sorted(os.listdir(pkg_path)):
        path = os.path.join(pkg_path, name)
        if os.path.isfile(path) and name.upper().startswith(ATTRIBUTION_PREFIXES):
            for raw in open(path, encoding="utf-8-sig", errors="replace"):
                line = raw.strip()
                if is_copyright_statement(line) and line not in found:
                    found.append(line)
    return found


def tag_commit(repo_url, version):
    """The commit of a release tag for the version, for a package whose nuspec names no commit or one GitHub does not have."""
    refs = subprocess.run(["git", "ls-remote", "--tags", repo_url], capture_output=True, text=True, check=True).stdout
    tags = {}
    for line in refs.splitlines():
        sha, ref = line.split("\t")
        tags[ref.removeprefix("refs/tags/")] = sha
    for candidate in (f"v{version}", version, f"dotnet-{version}"):
        # A peeled entry (name^{}) is the commit an annotated tag points at.
        if candidate + "^{}" in tags:
            return tags[candidate + "^{}"]
        if candidate in tags:
            return tags[candidate]
    sys.exit(f"{repo_url}: no tag for {version}; add the licence by hand")


def upstream_path(repo_url, commit):
    m = re.match(r"https://(?:www\.)?github\.com/([^/]+)/([^/]+?)(?:\.git)?/?$", repo_url)
    if not m:
        sys.exit(f"{repo_url}: not a GitHub repository URL; add the licence by hand")
    return f"licences/packages/{UPSTREAM_PREFIX}{m.group(1)}-{m.group(2)}-{commit[:12]}.txt".replace("..", "."), m.group(1), m.group(2)


def read_upstream(repo_url, nuspec_commit, version, fetch, saved):
    """The saved upstream licence for a repository at the package's commit (else its version tag), fetching and saving it
    once when --fetch is given."""
    if nuspec_commit:
        rel = upstream_path(repo_url, nuspec_commit)[0]
        if rel in saved:
            return rel
        # A commit GitHub does not have: the saved file for the release tag says so on its header.
        for other, text in saved.items():
            if f"Nuspec commit {nuspec_commit} is not on GitHub" in text.split("\n\n", 1)[0]:
                return other
        if not fetch:
            sys.exit(f"{repo_url}@{nuspec_commit[:12]}: no saved licence {rel}; run with --fetch once and commit the file")
        found = fetch_upstream(repo_url, nuspec_commit, saved)
        if found:
            return found
    commit = tag_commit(repo_url, version)
    rel = upstream_path(repo_url, commit)[0]
    if rel in saved:
        return rel
    if not fetch:
        sys.exit(f"{repo_url}@{commit[:12]}: no saved licence {rel}; run with --fetch once and commit the file")
    note = f"Nuspec commit {nuspec_commit} is not on GitHub; the release tag for {version} is used\n" if nuspec_commit else ""
    return fetch_upstream(repo_url, commit, saved, note) or sys.exit(f"{repo_url}@{commit[:12]}: no licence file found; add the licence by hand")


def fetch_upstream(repo_url, commit, saved, note=""):
    rel, owner, repo = upstream_path(repo_url, commit)
    for name in UPSTREAM_NAMES:
        url = f"https://raw.githubusercontent.com/{owner}/{repo}/{commit}/{name}"
        try:
            with urllib.request.urlopen(url, timeout=30) as r:
                body = r.read().decode("utf-8")
        except Exception:
            continue
        saved[rel] = f"Source: {url}\nRepository: {repo_url} at commit {commit}\n{note}\n" + body
        return rel
    return None


def write_licences(entries, copyrights, pkg_dir, saved, upstream_rel):
    out_dir = os.path.join(ROOT, "licences")
    shutil.rmtree(out_dir, ignore_errors=True)
    os.makedirs(os.path.join(out_dir, "packages"))
    for rel in sorted(set(upstream_rel.values())):
        with open(os.path.join(ROOT, rel), "w", encoding="utf-8") as f:
            f.write(saved[rel])

    def put(rel, body):
        with open(os.path.join(out_dir, rel), "w") as f:
            f.write(body)
        return "licences/" + rel

    def block_for(e):
        key = f"{e['package']}/{e['version']}"
        return f"{e['package']} {e['version']} - {e['source']}\n" + "".join(l + "\n" for l in copyrights[key])

    apache = None
    for e in entries:
        if e["licence"] == "Apache-2.0":
            for name in ("LICENSE.TXT", "LICENSE"):
                f = os.path.join(pkg_dir[f"{e['package']}/{e['version']}"], name)
                if os.path.exists(f) and "Apache License" in open(f).read(300):
                    apache = open(f).read()
                    break
        if apache:
            break
    if apache is None:
        sys.exit("No resolved Apache-2.0 package ships the licence text; add it by hand")

    shared = {"Apache-2.0": put("Apache-2.0.txt", apache)}
    for lic, template in (("MIT", None), ("BSD-2-Clause", BSD_2), ("BSD-3-Clause", BSD_3)):
        group = [e for e in entries if e["licence"] == lic]
        if not group:
            continue
        if lic == "MIT":
            body = "The MIT License (MIT)\n\n" + "\n".join(block_for(e) for e in group) + "\n" + MIT_TERMS
        else:
            body = ""
            for e in group:
                body += block_for(e) + "\n" + template.format(holder=holder_of(copyrights[f"{e['package']}/{e['version']}"])) + BSD_END + "\n" + "-" * 78 + "\n\n"
        shared[lic] = put(f"{lic}.txt", body)

    seen = {}
    for e in entries:
        key = f"{e['package']}/{e['version']}"
        files = [shared[e["licence"]]] if e["licence"] in shared else []
        for name in sorted(os.listdir(pkg_dir[key])):
            path = os.path.join(pkg_dir[key], name)
            if os.path.isfile(path) and name.upper().startswith(PACKAGE_FILE_PREFIXES):
                digest = hashlib.sha256(open(path, "rb").read()).hexdigest()
                if digest not in seen:
                    stem = os.path.splitext(name)[0].lower()
                    seen[digest] = "licences/packages/" + f"{e['package']}-{stem}.txt"
                    # Stored with LF line endings, as .gitattributes does for every text file, so a regenerated copy matches the committed one.
                    with open(path, encoding="utf-8-sig", errors="replace", newline=None) as src, \
                            open(os.path.join(ROOT, seen[digest]), "w", encoding="utf-8", newline="\n") as dst:
                        dst.write(src.read())
                files.append(seen[digest])
        if key in upstream_rel:
            files.append(upstream_rel[key])
        e["licenceFiles"] = files


def main():
    fetch = "--fetch" in sys.argv[1:]
    saved = {}
    for path in glob.glob(os.path.join(ROOT, "licences", "packages", UPSTREAM_PREFIX + "*.txt")):
        saved["licences/packages/" + os.path.basename(path)] = open(path, encoding="utf-8").read()
    upstream_rel = {}
    direct = direct_names()
    packages = {}
    assets = sorted(glob.glob(os.path.join(ROOT, "src", "*", "obj", "project.assets.json")))
    if not assets:
        sys.exit("No obj/project.assets.json under src/; run dotnet restore Gannet.slnx first.")
    for f in assets:
        for key, lib in json.load(open(f))["libraries"].items():
            if lib["type"] == "package":
                packages[key] = lib["path"]

    entries, copyrights, pkg_dir = [], {}, {}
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
        pkg_dir[key] = os.path.join(CACHE, packages[key])
        copyrights[key] = shipped_copyright_lines(pkg_dir[key])
        if spdx.startswith(("MIT", "BSD")) and not copyrights[key]:
            if repo is None or not repo.get("url"):
                sys.exit(f"{key}: ships no copyright line and its nuspec names no repository; add the licence by hand")
            repo_url = re.sub(r"\.git$", "", repo.get("url"))
            rel = read_upstream(repo_url, repo.get("commit"), version, fetch, saved)
            copyrights[key] = [l.strip() for l in saved[rel].splitlines() if is_copyright_statement(l)]
            copyrights[key] = list(dict.fromkeys(copyrights[key]))
            upstream_rel[key] = rel
        if spdx.startswith(("MIT", "BSD")) and not copyrights[key]:
            sys.exit(f"{key}: {spdx} asks for its copyright notice and no shipped or upstream licence has one")

    write_licences(entries, copyrights, pkg_dir, saved, upstream_rel)
    with open(os.path.join(ROOT, "docs", "licence-inventory.json"), "w") as out:
        json.dump(entries, out, indent=2)
        out.write("\n")

    lines = [
        "# Third-party notices",
        "",
        "gannet is MIT licensed (`LICENSE`). It uses the packages below, whose licences ask for a notice. Every",
        "package, whatever its licence, is listed in `docs/licence-inventory.json`, which",
        "`scripts/licence-inventory.py` writes from the restored package graph and this file from it. The Apache-2.0",
        "licence text, the MIT and BSD texts with each package's copyright, and every LICENSE or NOTICE file the packages ship are in `licences/`, which the image carries beside this file.",
        "",
    ]
    for lic in NOTICE_LICENCES:
        group = [e for e in entries if e["licence"] == lic]
        if not group:
            continue
        lines += [f"## {lic}", ""]
        for e in group:
            note = "; ".join(copyrights[f"{e['package']}/{e['version']}"])
            lines.append(f"- {e['package']} {e['version']} ({e['source']})" + (f": {note}" if note else ""))
        lines.append("")
    with open(os.path.join(ROOT, "THIRD-PARTY-NOTICES.md"), "w") as out:
        out.write("\n".join(lines))


main()
