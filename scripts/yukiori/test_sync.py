# SPDX-License-Identifier: MPL-2.0
"""Offline tests over the actual commit. No credentials or network required."""
import json
import os
import runpy
import subprocess
import sys
import unittest
import xml.etree.ElementTree as ET
from types import SimpleNamespace
from pathlib import Path
from unittest.mock import patch

import sync


class Metadata(unittest.TestCase):
    def test_api_origin_and_authentication(self):
        for token in ("", "test-only"):
            with self.subTest(authenticated=bool(token)), patch.object(sync, "API_TOKEN", token), \
                    patch("http.client.HTTPSConnection") as connect:
                connection = connect.return_value
                response = connection.getresponse.return_value.__enter__.return_value
                response.status = 200
                response.read.return_value = b'{"id": 42}'
                self.assertEqual(sync.api("commits/main"), {"id": 42})
                connect.assert_called_once_with("api.github.com", timeout=60)
                connection.request.assert_called_once()
                args, kwargs = connection.request.call_args
                self.assertEqual(args, ("GET", f"/repos/{sync.REPO}/commits/main"))
                self.assertEqual(kwargs["headers"].get("Authorization"), "Bearer " + token if token else None)
                self.assertTrue(kwargs["headers"]["User-Agent"])
                connection.close.assert_called_once()

    def test_redirects_and_limits_stop_before_following_or_retrying(self):
        for status in (301, 302, 303, 307, 308, 401, 403, 429):
            with self.subTest(status=status), patch.object(sync, "API_TOKEN", "test-only"), \
                    patch("http.client.HTTPSConnection") as connect:
                connection = connect.return_value
                response = connection.getresponse.return_value.__enter__.return_value
                response.status = status
                response.headers = {"Location": "https://example.invalid/"}
                with self.assertRaisesRegex(ValueError, f"^GitHub metadata HTTP {status}$"):
                    sync.api("commits/main")
                connect.assert_called_once()
                connection.request.assert_called_once()
                response.read.assert_not_called()
                connection.close.assert_called_once()

    def test_step_token_stays_out_of_git(self):
        head = "a" * 40
        env = {"GITHUB_SHA": head, "GITHUB_REPOSITORY": "Project-Yukiori/Yukiori",
               "YUKIORI_METADATA_TOKEN": "test-only"}

        def git(command, **kwargs):
            self.assertNotIn("YUKIORI_METADATA_TOKEN", os.environ)
            self.assertNotIn("test-only", str(command))
            if command[3:] == ["rev-parse", "HEAD"]:
                return subprocess.CompletedProcess(command, 0, head.encode())
            self.assertEqual(command[3:], ["show", head + ":SOURCE.json"])
            return subprocess.CompletedProcess(command, 0, json.dumps({"source": head, "run": "11"}).encode())

        with (
            patch.object(os, "environ", env),
            patch.object(sys, "argv", ["sync.py", "publish", "unused"]),
            patch.object(subprocess, "run", side_effect=git),
            patch("http.client.HTTPSConnection") as connect,
        ):
            connection = connect.return_value
            connection.getresponse.return_value.__enter__.return_value.status = 403
            with self.assertRaisesRegex(ValueError, "^GitHub metadata HTTP 403$"):
                runpy.run_path(sync.__file__, run_name="__main__")
            connection.request.assert_called_once()
            self.assertEqual(connection.request.call_args.kwargs["headers"]["Authorization"], "Bearer test-only")


class Projection(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.repo = Path(__file__).resolve().parents[2]
        cls.head = sync.git(cls.repo, "rev-parse", "HEAD").decode().strip()
        cls.original = sync.project(cls.repo, cls.head, "11")

    def changed(self, path, remove=None, value=b"// SPDX-License-Identifier: MPL-2.0\n"):
        paths, blobs, files = sync.read_source(self.repo, self.head)
        if remove:
            del blobs[remove], files[remove]
        if sync.selected(path):
            blobs[path] = sync.git(self.repo, "hash-object", "--stdin", data=value).decode().strip()
            files[path] = value
        with patch.object(sync, "read_source", return_value=(paths, blobs, files)):
            return sync.project(self.repo, "a" * 40, "12")

    def test_repeat_and_editor_only(self):
        self.assertEqual(sync.project(self.repo, self.head, "11"), self.original)
        other = self.changed("src/Mda.App/Edit.cs")
        self.assertNotEqual(other["SOURCE.json"], self.original["SOURCE.json"])
        self.assertIs(sync.plan(self.original, other), self.original)

    def test_engine_closure(self):
        files = self.original
        record = json.loads(files["SOURCE.json"])
        upstream = {name for name, _, _ in sync.objects(self.repo, self.head)}
        libraries = {p for p in upstream if p.startswith("src/Yukiori.") and p.endswith(".csproj")}
        self.assertEqual(len(libraries), 14)
        solution = ET.fromstring(files["Yukiori.slnx"])
        declared = {item.attrib["Path"] for item in solution.iter("Project")}
        self.assertEqual({p for p in declared if p.startswith("src/")}, libraries)
        self.assertEqual(set(record["dependencies"]), {Path(p).stem for p in libraries})
        for project in declared:
            self.assertIn(project, files)
            self.assertIn(Path(project).with_name("packages.lock.json").as_posix(), files)
        for name in upstream:
            if name.startswith("src/Yukiori."):
                self.assertIn(name, files)
        for link in ("build.py", "Yukiori.slnx", "examples/EngineHost/README.md"):
            self.assertIn(f"]({link})".encode(), files["README.md"])
        for name in ("examples/EngineHost/Info/mda-plugin.json", "scripts/setup-dxc.ps1",
                     "native/Mmd.Modern.Mikktspace/upstream/mikktspace.c",
                     "native/Mmd.Modern.Bullet/mmd_bullet.cpp",
                     "native/Mmd.Modern.Bullet.SoftBody/mmd_bullet_soft.cpp",
                     "third_party/smaa/SMAA.hlsl", "third_party/fsr1/ffx_fsr1.h"):
            self.assertIn(name, files)
        for name in ("src/Mda.Rendering.D3D9.Compatibility/A.cs", "src/Mda.App/UI.cs",
                     "native/Mmd.Modern.D3D9.Compatibility/host.cpp", "third_party/fsr-api/fsr.dll",
                     "tests/Yukiori.Formats.Tests/Fixtures/other.pmx", "tools/dxc/dxc.exe"):
            self.assertNotIn(name, files)
            self.assertFalse(sync.selected(name))

    def test_stage_lighting(self):
        for name in ("src/Yukiori.Core/StageLightLayout.cs",
                     "tests/Yukiori.Application.Tests/StageLightLayoutTests.cs",
                     "src/Yukiori.Rendering.D3D12/NativeLightShadowAtlasLayout.cs",
                     "src/Yukiori.Rendering.D3D12/Shaders/ModernV2/LightingFeedback.hlsli"):
            self.assertEqual(self.original[name], sync.git(self.repo, "show", f"{self.head}:{name}"))
        self.assertNotIn(b"Mda.App", self.original["src/Yukiori.Core/StageLightLayout.cs"])

    def test_soft_input_contract(self):
        pair = ("tests/native/soft_input.cpp", "native/Mmd.Modern.Bullet.SoftBody/mmd_soft_input.h")
        entries = list(sync.objects(self.repo, self.head))
        for path in pair:
            self.assertTrue(path in self.original, path)
            without = [entry for entry in entries if entry[0] != path]
            with patch.object(sync, "objects", return_value=without):
                with self.assertRaisesRegex(ValueError, "missing inputs"):
                    sync.read_source(self.repo, self.head)
        self.assertFalse(sync.selected("tests/native/other.cpp"))

    def test_branding_is_a_closed_set(self):
        directory = "scripts/yukiori/engine/branding/"
        for name in ("other.png", "font.ttf", "powered-by-yukiori-dark.png.bak"):
            self.assertFalse(sync.selected(directory + name))
        self.assertFalse(sync.selected("src/Mda.App/Assets/powered-by-yukiori-light.png"))
        marks = {path for path in self.original if path.endswith(".png")}
        self.assertEqual(marks, {"branding/powered-by-yukiori-dark.png",
                                 "branding/powered-by-yukiori-light.png"})
        for path in marks:
            self.assertIn(f"]({path})".encode(), self.original["README.md"])
            self.assertTrue(self.original[path].startswith(b"\x89PNG\r\n\x1a\n"))
            with self.assertRaisesRegex(ValueError, "branding"):
                sync.audit({path: self.original[path] + b"x"})

    def test_review_new_inputs(self):
        for path in sync.FIXTURES:
            with self.assertRaisesRegex(ValueError, "fixture"):
                sync.audit({path: b"changed"})
        for path in sync.REDACTION_TESTS:
            with self.assertRaisesRegex(ValueError, "private"):
                sync.audit({path: self.original[path] + b"\n"})
        for path in sync.ENGINE_NOTICES:
            with self.assertRaisesRegex(ValueError, "empty notice"):
                sync.audit({path: b""})
        with self.assertRaisesRegex(ValueError, "unresolved reference"):
            self.changed("src/Yukiori.Plugins/Yukiori.Plugins.csproj",
                         value=b'<!-- SPDX-License-Identifier: MPL-2.0 -->'
                               b'<Project><ProjectReference Include="Other.csproj"/></Project>')
        for path in ("src/Yukiori.Rendering.D3D12/Shaders/New.hlsl",
                     "src/Yukiori.Physics.Runtime/Driver.cs"):
            self.assertIn(path, sync.plan(self.original, self.changed(path)))

    def test_file_lifecycle(self):
        name = "src/Yukiori.Core/Test.cs"
        added = sync.plan(self.original, self.changed(name))
        self.assertIn(name, added)
        edited = sync.plan(added, self.changed(name, value=b"// SPDX-License-Identifier: MPL-2.0\n// edit"))
        self.assertNotEqual(added[name], edited[name])
        moved = sync.plan(edited, self.changed(name + ".cs"))
        self.assertNotIn(name, moved)
        self.assertIn(name + ".cs", moved)
        self.assertNotIn(name + ".cs", sync.plan(moved, self.original))

    def test_exclusions(self):
        for name in ["src/Mda.App/a.cs", "src/Yukiori.Core/a.pmx", "sdk/python/a.py",
                     ".github/workflows/unrelated.yml", "credentials.json"]:
            self.assertFalse(sync.selected(name))
        for name in ["../file", ".git/config", "src/AUX.cs", "bin/t.cs", "secrets/test.md"]:
            with self.assertRaises(ValueError):
                sync.audit({name: b""})
        with self.assertRaisesRegex(ValueError, "case collision"):
            sync.audit({"a": b"", "A": b""})

    def test_review_boundaries(self):
        for path, value, message in [
                ("LICENSE", b"", "empty notice"),
                ("src/Yukiori.Core/A.cs", b"// unknown", "license header"),
                ("src/Yukiori.Core/A.md", b"[oops](missing)", "broken link"),
                (sync.TABLE, b"", "CP932")]:
            with self.assertRaisesRegex(ValueError, message):
                self.changed(path, value=value)
        for name in sync.CONTROL.values():
            with self.assertRaisesRegex(ValueError, "control"):
                sync.plan(self.original, {**self.original, name: b""})

    def test_target_drift_and_recovery(self):
        files = {"a": b"abc"}
        oid = sync.git(self.repo, "hash-object", "--stdin", data=b"abc").decode().strip()
        good = [("a", "100644", oid)]
        for drift in [[], good + [("b", "100644", oid)], [("a", "100755", oid)],
                      [("a", "100644", "0" * 40)]]:
            with patch.object(sync, "objects", return_value=drift):
                with self.assertRaisesRegex(ValueError, "drift"):
                    sync.verify_tree(".", self.head, files)
        with patch.object(sync, "objects", return_value=good):
            sync.verify_tree(".", self.head, files)

    def test_prior_run_before_selection(self):
        wrong = sync.project(self.repo, self.head, "999")
        self.assertEqual({k for k in wrong if wrong[k] != self.original[k]},
                         {"README.md", "SOURCE.json"})
        for action in ("check", "prepare", "publish"):
            for requested in (self.head, "a" * 40):
                with (
                    self.subTest(action=action, requested=requested),
                    patch.object(sync, "os", environ=dict(GITHUB_SHA=self.head, SOURCE_SHA=requested,
                                                          GITHUB_REPOSITORY="Project-Yukiori/Yukiori")),
                    patch.object(sync, "git", side_effect=[self.head.encode(), wrong["SOURCE.json"]]),
                    patch.object(sync, "approved", return_value=(self.head, "11")) as approve,
                    self.assertRaisesRegex(ValueError, "wrong build run"),
                ):
                    sync.synchronize(SimpleNamespace(action=action))
                approve.assert_called_once_with(self.head)

    def test_provenance(self):
        run = dict(head_sha=self.head, head_branch="main", event="push", id=11,
                   conclusion="success", path=".github/workflows/build.yml",
                   head_repository=dict(full_name=sync.REPO))
        with patch.object(sync, "api", side_effect=[dict(workflow_runs=[run]), dict(sha=self.head)]):
            self.assertEqual(sync.approved(""), (self.head, "11"))
        for change in [dict(event="pull_request"), dict(conclusion="failure"),
                       dict(head_branch="other"), dict(head_repository=dict(full_name="other"))]:
            with patch.object(sync, "api", return_value=dict(workflow_runs=[run | change])):
                with self.assertRaises(ValueError):
                    sync.approved(self.head)
        with patch.object(sync, "api", return_value=dict(status="behind")):
            with self.assertRaises(ValueError):
                sync.ancestor(self.head, "1" * 40)


if __name__ == "__main__":
    unittest.main()
