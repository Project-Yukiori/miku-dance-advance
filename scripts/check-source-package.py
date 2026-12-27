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
        assert set(files) == tracked.keys() | {"source-manifest.json"}, "use a source-only archive"
        assert info["moduleIndex"] == "src/SOURCE_INDEX.json", "incorrect module index"
        assert archive.read(info["moduleIndex"])
        for name in ("LICENSE", "LICENSING.md", "CHANGELOG.md", "THIRD_PARTY_NOTICES.md"):
            assert archive.read(name), name
        for folder in ("examples/", "sdk/"):
            assert any(name.startswith(folder) for name in files), folder
        manifest = json.loads(archive.read("source-manifest.json"))
        assert info["sourceFiles"] == len(manifest) == len(tracked)
        assert {row["path"] for row in manifest} == tracked.keys()
        for row in manifest:
            name = row["path"]
            data = archive.read(name)
            assert len(data) == row["bytes"], name
            assert hashlib.sha256(data).hexdigest() == row["sha256"], name
            header = f"blob {len(data)}\0".encode()
            assert hashlib.new("sha256" if len(tracked[name]) == 64 else "sha1", header + data).hexdigest() == tracked[name], name
    print(f"Verified {len(tracked)} tracked files at {info['commit']}")


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Run without -O so package checks are enabled")
    verify(Path(sys.argv[1]))
