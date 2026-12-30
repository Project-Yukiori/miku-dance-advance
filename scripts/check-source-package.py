#!/usr/bin/env python3
# Copyright (c) 2026 luochen Yukitsune.
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

"""Compare a package-source.ps1 result with the exact Git tree, including binary fixtures."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import zipfile

from collections import Counter
from posixpath import dirname, normpath
from xml.etree import ElementTree

INDEX = "src/SOURCE_INDEX.json"


def verify_index(archive, tracked):
    # Independent of the generator and of any local, ignored index.
    meta = json.loads(archive.read("src/SOURCE_INDEX.metadata.json"))
    index = json.loads(archive.read(INDEX))
    assert archive.read(INDEX) == (json.dumps(index, ensure_ascii=False, indent=2) + "\n").encode()
    projects = meta.pop("projects")
    overrides = {f["path"]: f for f in meta.pop("sourceOverrides")}
    history = set(meta.pop("historicalSources"))
    support = {f["path"]: f for f in meta.pop("supportingFiles")}
    files = index.pop("files")
    extras = index.pop("supportingFiles")
    counts = index.pop("coverage")
    actual_projects = index.pop("projects")
    assert index == meta, "incorrect source metadata"

    sources = {p for p in tracked if p.split("/")[0] in {"src", "tools", "tests", "examples"}
               and not p.startswith("tools/perf/") and Path(p).suffix.lower() in {".cs", ".csproj"}}
    assert [f["path"] for f in files] == sorted(sources)
    assert {p["path"] for p in projects} == {p for p in sources if p.lower().endswith(".csproj")}
    assert history <= sources and overrides.keys() <= sources
    owners = Counter()
    for row in files + extras:
        path = row["path"]
        data = archive.read(path)
        assert row.pop("bytes") == len(data) and row.pop("sha256") == hashlib.sha256(data).hexdigest(), path
    for row in files:
        path = row["path"]
        owner = overrides.get(path) or max((p for p in projects if path.startswith(p["directory"] + "/")),
                                           key=lambda p: len(p["directory"]))
        name = owner["project"] if path in overrides else owner["name"]
        owners[name] += 1
        assert row == dict(path=path, project=name, role=owner["role"], productModule=owner["productModule"],
                           relatedProductModules=owner["relatedProductModules"],
                           kind="project" if path.lower().endswith(".csproj") else "csharp",
                           verificationStatus="source-hash-recorded; see-current-stage-for-tested-scope"
                           if path in history else "evidence-is-scoped-see-current-stage"), path
    for p in projects:
        path = p["path"]
        xml = ElementTree.fromstring(archive.read(path))
        def resolve(node):
            target = normpath(dirname(path) + "/" + node.attrib["Include"].replace("\\", "/"))
            assert target in tracked, target
            return target
        p["sourceAndProjectFileCount"] = owners[p["name"]]
        p["projectReferences"] = [resolve(n) for n in xml.findall(".//ProjectReference")]
        links = sorted({resolve(n) for n in xml.findall(".//Compile[@Include][@Link]")})
        if links:
            p["linkedSources"] = links
    assert actual_projects == projects, "incorrect project metadata or references"
    for path in tracked:
        role = None
        if path.startswith("src/Mda.App/") and (path.endswith(".axaml") or
                path.startswith("src/Mda.App/Assets/Fonts/") or
                path.startswith("src/Mda.App/Assets/Branding/") and path.endswith((".png", ".ico")) or
                path.startswith("src/Mda.App/Assets/Localization/") and path.endswith((".json", "/README.md"))):
            role = "product-support"
        if path.startswith("scripts/probes/") or path.startswith("scripts/") and Path(path).match("verify*.ps1"):
            role = "verification-only"
        if role:
            support.setdefault(path, dict(path=path, project="Mda.App", role=role, productModule="GUI"))
    assert extras == [support[p] for p in sorted(support)]
    assert counts == dict(expectedCsharpAndProjectFiles=len(sources), indexedCsharpAndProjectFiles=len(files),
                          missing=[], extra=[], supportingFileCount=len(extras),
                          srcCsharpAndProjectFiles=sum(p.startswith("src/") for p in sources),
                          testCsharpAndProjectFiles=sum(p.startswith("tests/") for p in sources),
                          sourceProjectCount=sum(p["directory"].startswith("src/") for p in projects),
                          testProjectCount=sum(p["role"] == "test" for p in projects),
                          toolProjectCount=sum(p["role"] == "tool" for p in projects))


def verify(path):
    root = Path(__file__).resolve().parents[1]
    info = json.loads(Path(str(path) + ".json").read_text(encoding="utf-8-sig"))
    assert info["sha256"] == hashlib.sha256(path.read_bytes()).hexdigest()
    commit = info["commit"]
    assert len(commit) in (40, 64) and all(c in "0123456789abcdef" for c in commit), "invalid commit"
    objects = subprocess.check_output(["git", "ls-tree", "-rz", commit], cwd=root)
    tracked = {}
    for entry in objects.rstrip(b"\0").split(b"\0"):
        header, name = entry.split(b"\t", 1)
        tracked[name.decode()] = header.split()[2].decode()
    with zipfile.ZipFile(path) as archive:
        files = [entry.filename for entry in archive.infolist() if not entry.is_dir()]
        assert len(files) == len(set(files)), "duplicate archive entry"
        assert set(files) == tracked.keys() | {"source-manifest.json", INDEX}, "use a source-only archive"
        assert info["moduleIndex"] == "src/SOURCE_INDEX.json", "incorrect module index"
        assert INDEX not in tracked
        verify_index(archive, tracked)
        for name in ("LICENSE", "LICENSING.md", "CHANGELOG.md", "THIRD_PARTY_NOTICES.md"):
            assert archive.read(name), name
        for folder in ("examples/", "sdk/"):
            assert any(name.startswith(folder) for name in files), folder
        manifest = json.loads(archive.read("source-manifest.json"))
        assert info["sourceFiles"] == len(manifest) == len(tracked) + 1
        assert {row["path"] for row in manifest} == tracked.keys() | {INDEX}
        for row in manifest:
            name = row["path"]
            data = archive.read(name)
            assert len(data) == row["bytes"], name
            assert hashlib.sha256(data).hexdigest() == row["sha256"], name
            if name == INDEX:
                continue
            header = f"blob {len(data)}\0".encode()
            assert hashlib.new("sha256" if len(tracked[name]) == 64 else "sha1", header + data).hexdigest() == tracked[name], name
    print(f"Verified {len(tracked)} tracked files at {info['commit']}")


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Run without -O so package checks are enabled")
    verify(Path(sys.argv[1]))
