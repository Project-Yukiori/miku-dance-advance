#!/usr/bin/env python3
# Copyright (c) 2026 luochen Yukitsune.
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

"""Exercise discovery in memory and check a real package against its Git commit."""
from copy import deepcopy
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from zipfile import ZipFile

from source_index import INDEX, METADATA, ROOT, checkout_paths, generate


class SourceIndexTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.paths = set(checkout_paths())
        cls.meta = json.loads((ROOT / METADATA).read_bytes())

    def build(self, changes=None, metadata=None):
        data = dict(changes or {})
        data[METADATA] = json.dumps(metadata or self.meta).encode()
        paths = {p for p in self.paths | data.keys() if data.get(p, True) is not None}
        return generate(paths, lambda p: data[p] if p in data else (ROOT / p).read_bytes())

    def test_parallel_additions_and_rename(self):
        before = self.build()
        a, b, c = ("src/Yukiori.Core/IndexProbe" + letter + ".cs" for letter in "ABC")
        for changes in ({a: b"A"}, {b: b"B"}, {a: b"A", b: b"B"}):
            after = self.build(changes)
            self.assertEqual(len(before["files"]) + len(changes), len(after["files"]))
            self.assertEqual(dict.fromkeys(changes, "Yukiori.Core"),
                             {f["path"]: f["project"] for f in after["files"] if f["path"] in changes})
        old = [f["path"] for f in before["files"] if f["project"] == "Yukiori.Core"
               and f["kind"] == "csharp" and f["path"] not in self.meta["historicalSources"]]
        modified, deleted, renamed = old[:3]
        after = self.build({modified: b"changed", deleted: None, renamed: None, c: (ROOT / renamed).read_bytes()})
        files = {f["path"]: f for f in after["files"]}
        self.assertEqual({f["path"] for f in before["files"]} - {deleted, renamed} | {c}, files.keys())
        self.assertEqual(sha256(b"changed").hexdigest(), files[modified]["sha256"])

    def test_bad_metadata(self):
        for mutation in (
            lambda m: m["projects"].pop(),
            lambda m: m["projects"][0].update(productModule="UnknownExample"),
            lambda m: m["supportingFiles"][0].update(role=None),
            lambda m: m["supportingFiles"][0].update(path="src/Mda.App/App.axaml.cs"),
            lambda m: m["supportingFiles"].append(m["supportingFiles"][0]),
            lambda m: m["sourceOverrides"][0].update(project="UnknownExample"),
            lambda m: m["historicalSources"].append("missing.cs"),
        ):
            meta = deepcopy(self.meta)
            mutation(meta)
            with self.assertRaises(ValueError):
                self.build(metadata=meta)

    @unittest.skipUnless(len(sys.argv) == 2 and sys.argv[1].endswith(".zip"), "requires source archive")
    def test_resealed_tampering(self):
        original = Path(sys.argv[1])
        check = [sys.executable, "-B", str(ROOT / "scripts/check-source-package.py")]
        subprocess.run([*check, original], check=True)
        with tempfile.TemporaryDirectory(dir=original.parent) as folder:
            altered = Path(folder) / "altered.zip"
            with ZipFile(original) as source, ZipFile(altered, "w") as target:
                index = json.loads(source.read(INDEX))
                index["files"][0]["project"] = "WrongOwner"
                data = (json.dumps(index, ensure_ascii=False, indent=2) + "\n").encode()
                manifest = json.loads(source.read("source-manifest.json"))
                next(r for r in manifest if r["path"] == INDEX).update(bytes=len(data), sha256=sha256(data).hexdigest())
                for name in source.namelist():
                    if name not in (INDEX, "source-manifest.json"):
                        target.writestr(name, source.read(name))
                target.writestr(INDEX, data)
                target.writestr("source-manifest.json", json.dumps(manifest))
            info = json.loads(Path(str(original) + ".json").read_bytes())
            info["sha256"] = sha256(altered.read_bytes()).hexdigest()
            Path(str(altered) + ".json").write_text(json.dumps(info), encoding="utf-8")
            result = subprocess.run([*check, altered], capture_output=True)
            self.assertNotEqual(0, result.returncode)
            self.assertIn(b"AssertionError", result.stderr)


if __name__ == "__main__":
    unittest.main(argv=sys.argv[:1])
