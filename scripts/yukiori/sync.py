# SPDX-License-Identifier: MPL-2.0
"""Project immutable MDA blobs. Only the installed target copy runs in CI."""
import argparse
import hashlib
import json
import os
import posixpath
import re
import subprocess
import urllib.request
from pathlib import Path

REPO = "Project-Yukiori/miku-dance-advance"
URL = "https://github.com/" + REPO
MODULES = ["Yukiori." + n for n in ("Core", "Physics", "Animation", "Formats", "Application")]
NOTICES = {
    "LICENSE", "LICENSING.md", "THIRD_PARTY_NOTICES.md", "third_party/saba/LICENCE.txt",
    "src/Yukiori.Physics.Bullet/LICENSE.Nanoem.txt", "src/Yukiori.Physics/LICENSE.Saba.txt",
    "src/Yukiori.Animation/LICENSE.BabylonMmd.txt", "src/Yukiori.Animation/LICENSE.Saba.txt",
    *("src/Yukiori.Formats/LICENSE." + s + ".txt" for s in
      ("MikuDanceStudio", "SharpZipLib", "TinyXFileLoader", "unicode")),
    *("third_party/nanoem-pmm/LICENSE." + s for s in ("MIT", "MPL", "md")),
}
TABLE = "src/Yukiori.Formats/Resources/cp932-duplicates.bin"
BASE = "scripts/yukiori/"
CONTROL = {BASE + "sync.py": ".github/sync.py",
           BASE + "workflow.yml": ".github/workflows/sync.yml"}
TEMPLATES = {**CONTROL, BASE + "home.md.in": "README.md",
             BASE + "sample.csproj.in": "sample.csproj", BASE + "standalone.py": "standalone.py"}
REQUIRED = NOTICES | set(TEMPLATES) | {
    TABLE, "Directory.Build.props", "global.json", "scripts/sdk/Host.cs",
    "scripts/sdk/Yukiori.Notices.xml", "src/Yukiori.Formats/Resources/README.md",
    *(f"scripts/sdk/sample/{s}.cs" for s in
      ("Cpu", "Quickstart", "Fixtures", "CharacterHost", "ContractV1")),
    *(f"src/{n}/{p}" for n in MODULES for p in (n + ".csproj", "packages.lock.json")),
}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def git(repo, *args, data=None):
    return subprocess.run(["git", "-C", str(repo), *args], input=data,
                          stdout=subprocess.PIPE, check=True).stdout


def checked_sha(value):
    require(re.fullmatch("[0-9a-f]{40}", value), "expected full source SHA")
    return value


def selected(name):
    parts = name.split("/")
    return name in REQUIRED or (len(parts) >= 3 and parts[0] == "src" and
                                parts[1] in MODULES and name.endswith((".cs", ".md")))


def objects(repo, commit):
    for entry in git(repo, "ls-tree", "-rz", checked_sha(commit)).split(b"\0"):
        if entry:
            meta, name = entry.decode().split("\t", 1)
            mode, kind, oid = meta.split()
            yield name, mode, oid


def read_source(repo, commit):
    paths = {}
    inputs = {}
    for name, mode, oid in objects(repo, commit):
        paths[name] = mode
        if selected(name):
            require(mode == "100644", "not a regular source file: " + name)
            inputs[name] = oid
    require(REQUIRED <= inputs.keys(), "missing inputs: " + str(REQUIRED - inputs.keys()))
    raw = git(repo, "cat-file", "--batch", data="".join(x + "\n" for x in inputs.values()).encode())
    files = {}
    pos = 0
    for name, oid in inputs.items():
        end = raw.index(b"\n", pos)
        actual, kind, size = raw[pos:end].decode().split()
        require((actual, kind) == (oid, "blob"), "missing blob")
        pos = end + 1
        files[TEMPLATES.get(name, name)] = raw[pos:pos + int(size)]
        pos += int(size) + 1
    return paths, inputs, files


def audit(files):
    require(len({p.casefold() for p in files}) == len(files), "case collision")
    for name, data in files.items():
        for part in name.split("/"):
            require(re.fullmatch(r"[a-zA-Z0-9._-]+", part) and not part.endswith(".") and
                    not re.fullmatch(r"(?i)(\.git|bin|obj|private|secrets|con|prn|aux|nul|com\d|lpt\d)(\..*)?",
                                     part), "unsafe path: " + name)
        if name == TABLE:
            require(sha(data) == "01687ea895a61cd9ad8bb9a8e4c01272ca2503d0b6344c258b0d3b5f475749bb",
                    "review CP932 mapping and license")
            continue
        text = data.decode("utf-8-sig")
        if name in NOTICES:
            require(text.strip(), "empty notice: " + name)
        if name.endswith((".cs", ".csproj", ".props", ".xml", ".py", ".yml")):
            require("SPDX-License-Identifier: MPL-2.0" in text, "license header: " + name)
        require("\0" not in text and not re.search(
            r"(?i)(?:\b[a-z]:[\\/]users[\\/]|/(?:home|users)/[\w.-]+/|-----BEGIN [^-]*PRIVATE KEY"
            r"|gh[pousr]_[\da-z]{20,}|github_pat_[a-z0-9_]{20,}|AKIA[0-9A-Z]{16}"
            r"|authorization:\s*bearer\s+|(?:password|api_key|access_token)\s*=\s*['\x22][^'\x22]{8,})",
            text), "private pattern: " + name)


def project(repo, commit, run):
    paths, inputs, files = read_source(repo, commit)
    require("scripts/sdk/CONTRACT.md" in paths, "upstream contract missing")
    require(re.fullmatch("[1-9][0-9]*", run), "build run id")
    build = f"{URL}/actions/runs/{run}"
    files["README.md"] = files["README.md"].replace(b"@SOURCE@", commit.encode()).replace(
        b"@RUN@", build.encode())
    files[".gitattributes"] = b"* -text\n"

    def qualify(match):
        link = match[1]
        if link.startswith(("https://", "http://", "#")):
            return match[0]
        path = posixpath.normpath(posixpath.join(posixpath.dirname(name), link.split("#")[0]))
        if path in files or path == "SOURCE.json":
            return match[0]
        if path in paths:
            return f"]({URL}/blob/{commit}/{path}" + link[len(link.split("#")[0]):] + ")"
        require(any(p.startswith(path + "/") for p in paths), f"broken link {name}: {link}")
        return f"]({URL}/tree/{commit}/{path})"

    for name, data in files.items():
        if name.endswith(".md"):
            files[name] = re.sub(r"\]\(([^)]+)\)", qualify, data.decode()).encode()
    audit(files)
    dependencies = dict(Core=[], Physics=[], Animation=["Yukiori.Core"],
                        Formats=["Yukiori.Core", "SharpZipLib"], Application=MODULES[:-1])
    record = dict(source=commit, url=URL, run=run, build=build, blobs=inputs,
                  notices=sorted(NOTICES),
                  dependencies={"Yukiori." + k: v for k, v in dependencies.items()},
                  files={p: sha(data) for p, data in files.items()})
    files["SOURCE.json"] = (json.dumps(record, indent=2, sort_keys=True) + "\n").encode()
    return files


def api(path):
    request = urllib.request.Request("https://api.github.com/repos/" + REPO + "/" + path,
                                     headers={"Accept": "application/vnd.github+json"})
    with urllib.request.urlopen(request, timeout=60) as response:
        return json.load(response)


def ancestor(old, new):
    if old != new:
        comparison = api(f"compare/{checked_sha(old)}...{checked_sha(new)}?per_page=1")
        require(comparison["status"] == "ahead", "not a forward main update")


def approved(requested):
    query = "actions/workflows/build.yml/runs?event=push&branch=main&status=success&per_page=1"
    if requested:
        query += "&head_sha=" + checked_sha(requested)
    runs = api(query)["workflow_runs"]
    require(runs, "no successful main push build")
    run = runs[0]
    commit = checked_sha(run["head_sha"])
    require(run["head_branch"] == "main" and run["event"] == "push" and
            run["conclusion"] == "success" and run["path"] == ".github/workflows/build.yml" and
            run["head_repository"]["full_name"] == REPO and requested in ("", commit),
            "wrong build provenance")
    ancestor(commit, api("commits/main")["sha"])
    return commit, str(run["id"])


def fetch(repo, commit):
    git(repo, "fetch", "--no-tags", "--depth=1", URL + ".git", checked_sha(commit))
    require(git(repo, "rev-parse", "FETCH_HEAD").decode().strip() == commit, "wrong revision")


def verify_tree(target, head, expected):
    actual = {p: (mode, oid) for p, mode, oid in objects(target, head)}
    require(actual.keys() == expected.keys(), "target drift: paths")
    for name, data in expected.items():
        oid = hashlib.sha1(b"blob %d\0" % len(data) + data).hexdigest()
        require(actual[name] == ("100644", oid), "target drift: " + name)


def plan(previous, candidate):
    for name in CONTROL.values():
        require(previous[name] == candidate[name], "review control update via target PR")
    # Compare input objects before stamping links, provenance and the build run.
    if json.loads(previous["SOURCE.json"])["blobs"] == json.loads(candidate["SOURCE.json"])["blobs"]:
        return previous
    return candidate


def write(folder, files):
    folder.mkdir()
    for name, data in files.items():
        path = folder / name
        path.parent.mkdir(parents=True, exist_ok=True)
        with path.open("xb") as stream:
            stream.write(data)


def publish(head, folder, files):
    # Build an index from data only. No checkout, hooks or build of the candidate.
    names = sorted(files)
    paths = "".join((folder / n).as_posix() + "\n" for n in names)
    ids = git(".", "hash-object", "-w", "--no-filters", "--stdin-paths",
              data=paths.encode()).decode().splitlines()
    git(".", "read-tree", "--empty")
    rows = "".join(f"100644 {oid}\t{n}\n" for n, oid in zip(names, ids, strict=True))
    git(".", "update-index", "--index-info", data=rows.encode())
    tree = git(".", "write-tree").decode().strip()
    source = json.loads(files["SOURCE.json"])["source"]
    commit = git(".", "-c", "user.name=github-actions[bot]", "-c",
                 "user.email=41898282+github-actions[bot]@users.noreply.github.com",
                 "commit-tree", tree, "-p", head, "-m", f"同步 {URL}/commit/{source}").decode().strip()
    verify_tree(".", commit, files)
    require(remote_head() == head, "target moved during verification")
    git(".", "push", "origin", commit + ":refs/heads/main")
    require(remote_head() == commit, "check remote after push")
    print("Published", commit, source)


def remote_head():
    return git(".", "ls-remote", "origin", "refs/heads/main").decode().split()[0]


def synchronize(args):
    head = checked_sha(os.environ["GITHUB_SHA"])
    require(os.environ["GITHUB_REPOSITORY"] == "Project-Yukiori/Yukiori", "target repository")
    require(git(".", "rev-parse", "HEAD").decode().strip() == head, "wrong checkout")
    record = json.loads(git(".", "show", head + ":SOURCE.json"))
    old = checked_sha(record["source"])
    repo = args.output.with_name("upstream.git")
    repo.mkdir()
    git(repo, "init", "--bare")
    fetch(repo, old)
    previous = project(repo, old, record["run"])
    verify_tree(".", head, previous)
    files = previous
    if args.action == "check":
        require(approved(old)[1] == record["run"], "wrong build run")
    else:
        require(os.environ["GITHUB_REF"] == "refs/heads/main" and remote_head() == head,
                "stale target or wrong ref")
        commit, run = approved(os.environ.get("SOURCE_SHA", ""))
        ancestor(old, commit)
        if old != commit:
            fetch(repo, commit)
            files = plan(previous, project(repo, commit, run))
    write(args.output, files)
    digest = sha(files["SOURCE.json"])
    print("Selected", json.loads(files["SOURCE.json"])["source"], digest)
    if args.action == "publish":
        require(digest == os.environ["VERIFIED"], "candidate changed")
        if files != previous:
            publish(head, args.output, files)
        else:
            print("Unchanged")
    elif args.action == "prepare":
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
            print("digest=" + digest, file=output)
            print("source=" + commit, file=output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("action", choices=("export", "check", "prepare", "publish"))
    parser.add_argument("output", type=Path)
    parser.add_argument("--repo", type=Path)
    parser.add_argument("--source")
    parser.add_argument("--run")
    args = parser.parse_args()
    if args.action == "export":
        write(args.output, project(args.repo, args.source, args.run))
    else:
        synchronize(args)
