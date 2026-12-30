#!/usr/bin/env python3
# Copyright (c) 2026 luochen Yukitsune.
# SPDX-License-Identifier: MPL-2.0
"""Build the source inventory from either a checkout or the bytes in a Git archive."""
import argparse
from collections import Counter
from hashlib import sha256
import json
import os
from pathlib import Path, PurePosixPath
from posixpath import normpath
import tempfile
from xml.etree import ElementTree
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
INDEX = "src/SOURCE_INDEX.json"
METADATA = "src/SOURCE_INDEX.metadata.json"
SKIP = {"bin", "obj", ".vs", ".idea", "__pycache__", "TestResults", ".git"}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, f"Duplicate key: {key}")
        result[key] = value
    return result


def checkout_paths():
    def fail(error):
        raise error

    for base, dirs, files in os.walk(ROOT, onerror=fail):
        dirs[:] = [name for name in dirs if name not in SKIP]
        for name in files:
            yield (Path(base) / name).relative_to(ROOT).as_posix()


def source_paths(paths):
    return {p for p in paths if p.startswith(("src/", "tests/", "tools/", "examples/"))
            and not p.startswith("tools/perf/") and p.lower().endswith((".cs", ".csproj"))}


def discover_support(paths):
    for path in paths:
        name = PurePosixPath(path).name
        if (path.startswith("src/Mda.App/") and path.endswith(".axaml")
                or path.startswith("src/Mda.App/Assets/Branding/") and path.endswith((".png", ".ico"))
                or path.startswith("src/Mda.App/Assets/Fonts/")
                or path.startswith("src/Mda.App/Assets/Localization/") and
                (name.endswith(".json") or name == "README.md")):
            yield path, "product-support"
        elif (path.startswith("scripts/probes/") or path.startswith("scripts/")
              and name.startswith("verify") and name.endswith(".ps1")):
            yield path, "verification-only"


def generate(paths, read):
    require(METADATA in paths, f"Missing {METADATA}")
    index = json.loads(read(METADATA), object_pairs_hook=unique)
    require(index["schemaVersion"] == 1 and index["repositoryRoot"] == ".", "Invalid metadata header")
    require(not {"generatedAtUtc", "coverage", "files"}.intersection(index), "Derived fields in metadata")
    sources = source_paths(paths)
    projects = unique((p["path"], p) for p in index["projects"])
    names = unique((p["name"], p) for p in projects.values())
    directories = unique((p["directory"], p) for p in projects.values())
    actual = {p for p in sources if p.lower().endswith(".csproj")}
    require(actual == projects.keys(), f"Project set mismatch: {actual ^ projects.keys()}")
    modules = set(index["productModules"])
    require(len(modules) == len(index["productModules"]) and all(isinstance(m, str) and m for m in modules),
            "Invalid product modules")

    def validate_module(entry, support=False):
        path = entry["path"]
        module = entry["productModule"]
        require(module is None or module in modules or (support and module == "cross-module-build"),
                f"Invalid product module: {path}")
        related = entry.get("relatedProductModules", [])
        require(isinstance(related, list) and all(m in modules for m in related), f"Invalid related modules: {path}")

    linked = set()
    for path, project in projects.items():
        validate_module(project)
        directory = project["directory"]
        require(directory == str(PurePosixPath(path).parent), f"Invalid project directory: {path}")
        require(not {"linkedSources", "projectReferences", "sourceAndProjectFileCount"}.intersection(project),
                f"Derived project fields: {path}")
        require(PurePosixPath(path).stem == project["name"], f"Project name mismatch: {path}")
        require(project["role"] in {"example", "test", "tool", "product"}, f"Unknown project role: {path}")
        xml = ElementTree.fromstring(read(path))

        def target(node):
            rel = normpath(directory + "/" + node.attrib["Include"].replace("\\", "/"))
            require(rel in paths, f"Missing reference from {path}: {rel}")
            return rel

        refs = [target(node) for node in xml.iter("ProjectReference")]
        require(all(ref in projects for ref in refs), f"Unknown project reference: {path}")
        project["projectReferences"] = refs
        links = {target(node) for node in xml.iter("Compile") if "Link" in node.attrib and "Include" in node.attrib}
        if links:
            project["linkedSources"] = sorted(links)
            linked.update(links)

    def measure(path):
        require(path in paths, f"Missing indexed file: {path}")
        data = read(path)
        return dict(bytes=len(data), sha256=sha256(data).hexdigest())

    overrides = unique((f["path"], f) for f in index.pop("sourceOverrides"))
    historical = index.pop("historicalSources")
    require(len(set(historical)) == len(historical), "Duplicate historical source")
    historical = set(historical)
    require(historical <= sources, f"Stale historical sources: {historical - sources}")
    require(overrides.keys() <= sources & linked, "Overrides must identify linked sources")
    files = []
    for path in sorted(sources):
        owner = overrides.get(path)
        if owner is not None:
            validate_module(owner)
            require(owner["role"] in {"example", "product", "test", "tool"}, f"Invalid override role: {path}")
            project = owner["project"]
            if project in names:
                require(path in names[project].get("linkedSources", []), f"Invalid link owner: {path}")
            else:
                require(project == PurePosixPath(path).parent.name, f"Invalid shared owner: {path}")
        else:
            owner = next((directories[str(d)] for d in PurePosixPath(path).parents if str(d) in directories), None)
            require(owner is not None, f"No project for {path}")
            project = owner["name"]
        status = ("source-hash-recorded; see-current-stage-for-tested-scope" if path in historical
                  else "evidence-is-scoped-see-current-stage")
        files.append(dict(path=path, project=project, role=owner["role"], productModule=owner["productModule"],
                          relatedProductModules=owner["relatedProductModules"],
                          kind="project" if path in projects else "csharp", verificationStatus=status, **measure(path)))
    index["files"] = files
    counts = Counter(f["project"] for f in files)
    for name, project in names.items():
        project["sourceAndProjectFileCount"] = counts[name]

    support = unique((f["path"], f) for f in index["supportingFiles"])
    for path, role in discover_support(paths):
        support.setdefault(path, dict(path=path, project="Mda.App", role=role, productModule="GUI"))
    require(not sources.intersection(support), "Duplicate source and support path")
    for path, entry in support.items():
        validate_module(entry, support=True)
        require(entry["role"] in {"third-party-source", "tool", "build-support", "verification-only", "product-support",
                                  "test", "example-support", "optional-native-runtime", "product"},
                f"Invalid support role: {path}")
        require(entry["project"] in names or entry["project"] == "solution-wide", f"Unknown support owner: {path}")
        require(not {"bytes", "sha256"}.intersection(entry), f"Derived support fields: {path}")
        entry.update(measure(path))
    index["supportingFiles"] = [support[p] for p in sorted(support)]
    for command in index["verificationEntryPoints"]:
        require(command.split()[0] in paths, f"Missing verification entry: {command}")
    index["coverage"] = dict(
        expectedCsharpAndProjectFiles=len(sources), indexedCsharpAndProjectFiles=len(files), missing=[], extra=[],
        srcCsharpAndProjectFiles=sum(p.startswith("src/") for p in sources),
        testCsharpAndProjectFiles=sum(p.startswith("tests/") for p in sources),
        sourceProjectCount=sum(p.startswith("src/") for p in projects),
        testProjectCount=sum(p["role"] == "test" for p in projects.values()),
        toolProjectCount=sum(p["role"] == "tool" for p in projects.values()), supportingFileCount=len(support))
    return index


def encode(index):
    return (json.dumps(index, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def main():
    parser = argparse.ArgumentParser()
    modes = parser.add_mutually_exclusive_group(required=True)
    modes.add_argument("--check", action="store_true")
    modes.add_argument("--update", action="store_true")
    modes.add_argument("--stdout", action="store_true")
    modes.add_argument("--archive", type=Path)
    args = parser.parse_args()
    if args.archive:
        with ZipFile(args.archive, "a") as archive:
            paths = {e.filename for e in archive.infolist() if not e.is_dir()}
            require(INDEX not in paths, f"Unexpected tracked {INDEX}")
            archive.writestr(INDEX, encode(generate(paths, archive.read)))
        return

    def read_local(path):
        source = ROOT / path
        require(not source.is_symlink() and source.resolve().is_relative_to(ROOT), f"Invalid source path: {path}")
        return source.read_bytes()

    index = generate(set(checkout_paths()), read_local)
    target = ROOT / INDEX
    require(not target.is_symlink(), f"Invalid index path: {INDEX}")
    if args.update:
        stream = tempfile.NamedTemporaryFile(dir=target.parent, delete=False)
        try:
            with stream:
                stream.write(encode(index))
            os.replace(stream.name, target)
        finally:
            Path(stream.name).unlink(missing_ok=True)
    if args.update or target.exists():
        require(target.read_bytes() == encode(index), f"Stale or modified {INDEX}. Run update-source-index.ps1 -Update.")
    if args.stdout:
        print(json.dumps(index, ensure_ascii=True))
    else:
        c = index["coverage"]
        print(json.dumps(dict(status="ok", files=len(index["files"]), src=c["srcCsharpAndProjectFiles"],
                              tests=c["testCsharpAndProjectFiles"], support=len(index["supportingFiles"]))))


if __name__ == "__main__":
    main()
