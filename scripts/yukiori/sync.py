# SPDX-License-Identifier: MPL-2.0
"""Project immutable MDA blobs. Only the installed target copy runs in CI."""
import argparse
import hashlib
import http.client
import json
import os
import posixpath
import re
import subprocess
import xml.etree.ElementTree as ET
from pathlib import Path

API_TOKEN = None
REPO = "Project-Yukiori/miku-dance-advance"
URL = "https://github.com/" + REPO
MODULES = ["Yukiori." + n for n in ("Core", "Physics", "Animation", "Formats", "Application")]
ENGINE = MODULES + ["Yukiori." + n for n in (
    "Physics.Bepu", "Physics.Bullet", "Physics.Runtime", "Rendering.D3D12",
    "Plugins", "Plugins.Contracts", "ViewOutput", "ViewOutput.D3D12", "ViewOutput.FFmpeg")]
TESTS = ["Yukiori." + n for n in (
    "Application.Tests", "Formats.Tests", "PluginFixture", "PluginFixture.PrivateDependency",
    "Plugins.Tests", "ViewOutput.Tests", "ViewOutput.FFmpeg.Tests")]
EXAMPLES = ["Mda.HelloPlugin", "Mda.ShowcasePlugin"]
NATIVE = ("native/Mmd.Modern.Bullet/", "native/Mmd.Modern.Bullet.SoftBody/",
          "native/Mmd.Modern.Mikktspace/", "third_party/bullet-2.75/")
SUPPORT = ("third_party/nuget-notices/", "third_party/fsr1/", "third_party/smaa/",
           "third_party/fsr-api/", "third_party/xess-api/", "tools/dxc/")
# These two privacy tests deliberately contain synthetic user directories.
# Any edit falls back to the normal privacy gate until reviewed.
REDACTION_TESTS = {
    "tests/Yukiori.Formats.Tests/Rights/AssetRightsHelperTests.cs":
        "9cd3efc5dcb8b06cac13c23d367de3b2512e59b48b523ef129622579e8ea7825",
    "tests/Yukiori.Formats.Tests/Rights/AssetRightsMetadataReaderTests.cs":
        "e63921709ec5a3ea2b198fb9d8a85ac607c285d0802d0f772c920bc23f86ae0a",
}
FIXTURES = {
    "tests/Yukiori.Application.Tests/Fixtures/pmm-v1-one-model.pmm":
        "f51dc2826283b2c675983ec6e51b8089bb1aa0a0ecdb7c11b22cb3819fcb68d6",
    "tests/Yukiori.Formats.Tests/Fixtures/rich-w1-uv4.pmx":
        "1b7a9f2e2e30bf0b14f714f27278ad3957e640871018abf0cd03482027db5134",
}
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
MARKS = {
    "branding/powered-by-yukiori-dark.png":
        "162507f3c4478ade877d369c060b4525b618b262d4e17b66768b3d992466d38f",
    "branding/powered-by-yukiori-light.png":
        "20088cc4976a83ed6465e1042234b45965d9533a833fefc8bebbc2c2932c0977",
}
CONTROL = {BASE + "sync.py": ".github/sync.py",
           BASE + "workflow.yml": ".github/workflows/sync.yml"}
TEMPLATES = {**CONTROL, BASE + "home.md.in": "README.md",
             BASE + "sample.csproj.in": "sample.csproj", BASE + "standalone.py": "standalone.py"}
ENGINE_NOTICES = {
    "src/Yukiori.Physics.Bepu/LICENSE.Bepu.txt",
    *("src/Yukiori.Physics.Bullet/" + name for name in
      ("LICENSE.Bullet.txt", "LICENSE.BulletCredits.txt", "GIMPACT-LICENSE-ZLIB.TXT")),
    "native/Mmd.Modern.Mikktspace/LICENSE.MikkTSpace.txt",
    "native/Mmd.Modern.Bullet.SoftBody/LICENSE.Bullet.txt",
    "native/Mmd.Modern.Bullet.SoftBody/LICENSE.Nanoem.txt",
    "native/Mmd.Modern.Bullet.SoftBody/upstream/BulletLicense.txt",
    "third_party/bullet-2.75/BulletLicense.txt", "third_party/bullet-2.75/AUTHORS",
    "third_party/fsr1/LICENSE.txt", "third_party/smaa/LICENSE.txt",
    "third_party/fsr-api/LICENSE.md", "third_party/fsr-api/3rdpartynotice.md",
    "third_party/xess-api/LICENSE.txt", "third_party/xess-api/third-party-programs.txt",
    *("tools/dxc/licenses/LICENSE-" + n + ".txt" for n in ("LLVM", "MIT", "MS")),
}
REQUIRED = NOTICES | ENGINE_NOTICES | set(TEMPLATES) | set(FIXTURES) | {
    BASE + "engine/branding/README.md", *(BASE + "engine/" + path for path in MARKS),
    "sdk/python/yukiori_commands/tests/vectors/canonical_json_vectors.json",
    "scripts/sdk/CONTRACT.md", BASE + "engine/Yukiori.slnx", BASE + "engine/build.py",
    *(BASE + "engine/examples/EngineHost/" + n for n in (
        "EngineHost.csproj", "Info/EngineInfo.csproj", "Info/mda-plugin.json", "Program.cs",
        "Frames.cs", "Ball.cs", "Info/Info.cs", "README.md", "check.py")),
    "native/Mmd.Modern.Bullet/mmd_bullet.cpp", "native/Mmd.Modern.Bullet.SoftBody/mmd_bullet_soft.cpp",
    "native/Mmd.Modern.Mikktspace/mmd_mikktspace.c", "native/Mmd.Modern.Mikktspace/upstream/mikktspace.c",
    "third_party/smaa/SMAA.hlsl", "third_party/fsr1/ffx_fsr1.h",
    "scripts/build-bullet.py", "scripts/build-bullet-soft.py", "scripts/bullet_soft_sources.py",
    "scripts/setup-dxc.ps1", "tools/dxc/manifest.json", "third_party/nuget-notices/manifest.json",
    "tests/Mda.Integration.Tests/Support/MdaWorkRoot.cs",
    "tests/Yukiori.Application.Tests/Fixtures/original-camera-main.json",
    "tests/native/soft_input.cpp", "native/Mmd.Modern.Bullet.SoftBody/mmd_soft_input.h",
    "tests/native/soft_cluster_plane_probe.cpp", "tests/native/soft_shared_cluster_probe.cpp",
    "docs/development/plugins.md", "docs/development/background-video-decoding.md",
    *(f"examples/{n}/mda-plugin.json" for n in EXAMPLES),
    TABLE, "Directory.Build.props", "global.json", "scripts/sdk/Host.cs",
    "scripts/sdk/Yukiori.Notices.xml", "src/Yukiori.Formats/Resources/README.md",
    *(f"scripts/sdk/sample/{s}.cs" for s in
      ("Cpu", "Quickstart", "Fixtures", "CharacterHost", "ContractV1")),
    *(f"{root}/{n}/{p}" for root, names in (("src", ENGINE), ("tests", TESTS), ("examples", EXAMPLES))
      for n in names for p in (n + ".csproj", "packages.lock.json")),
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
    if name in REQUIRED:
        return True
    if name.startswith(NATIVE):
        return name.endswith((".cpp", ".h", ".c", ".json", ".md", "/CMakeLists.txt", "/build.ps1"))
    if name.startswith(SUPPORT):
        return name.endswith((".h", ".hlsl", ".txt", ".json", ".md", "/LICENSE",
                              "/AUTHORS", "/COPYING", "/LICENSE.MaterialDesignIcons"))
    if name.startswith(BASE + "engine/examples/EngineHost/"):
        return name.endswith((".cs", ".md", ".py"))
    if name.startswith("docs/development/plugins/"):
        return name.endswith(".md")
    root, _, rest = name.partition("/")
    project = rest.partition("/")[0]
    return ((root == "src" and project in ENGINE and name.endswith((".cs", ".md", ".hlsl", ".hlsli")))
            or (root == "tests" and project in TESTS and name.endswith(".cs"))
            or (root == "examples" and project in EXAMPLES and name.endswith(".cs")))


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
        target = TEMPLATES.get(name, name.removeprefix(BASE + "engine/"))
        require(target not in files, "duplicate target: " + target)
        files[target] = raw[pos:pos + int(size)]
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
        if name in MARKS:
            require(sha(data) == MARKS[name], "review branding asset: " + name)
            continue
        if name in FIXTURES:
            require(sha(data) == FIXTURES[name], "review synthetic fixture: " + name)
            continue
        legacy = (name.startswith("third_party/bullet-2.75/") or name.endswith("GIMPACT-LICENSE-ZLIB.TXT")
                  or name == "third_party/smaa/SMAA.hlsl")
        text = data.decode("latin1" if legacy else "utf-8-sig")
        if name in NOTICES | ENGINE_NOTICES:
            require(text.strip(), "empty notice: " + name)
        if not name.startswith("third_party/") and name.endswith(
                (".cs", ".csproj", ".props", ".xml", ".py", ".yml", ".ps1", ".hlsl", ".hlsli")):
            require("SPDX-License-Identifier: MPL-2.0" in text, "license header: " + name)
        if name in REDACTION_TESTS and sha(data) == REDACTION_TESTS[name]:
            continue
        require("\0" not in text and not re.search(
            r"(?i)(?:\b[a-z]:[\\/]users[\\/]|/(?:home|users)/[\w.-]+/|-----BEGIN [^-]*PRIVATE KEY"
            r"|gh[pousr]_[\da-z]{20,}|github_pat_[a-z0-9_]{20,}|AKIA[0-9A-Z]{16}"
            r"|authorization:\s*bearer\s+|(?:password|api_key|access_token)\s*=\s*['\x22][^'\x22]{8,})",
            text), "private pattern: " + name)


def project(repo, commit, run):
    paths, inputs, files = read_source(repo, commit)
    require(re.fullmatch("[1-9][0-9]*", run), "build run id")
    build = f"{URL}/actions/runs/{run}"
    require("scripts/sdk/CONTRACT.md" in files, "upstream contract missing")
    files["README.md"] = files["README.md"].replace(b"@SOURCE@", commit.encode()).replace(
        b"@RUN@", build.encode())
    files[".gitattributes"] = b"* -text\n"

    def qualify(match):
        link = match[1]
        if link.startswith(("https://", "http://", "#")):
            return match[0]
        path = posixpath.normpath(posixpath.join(posixpath.dirname(name), link.split("#")[0]))
        # Templates use upstream names so earlier sync clients can reach the
        # control-change gate even when a new target directory is introduced.
        if name == "README.md" and path.startswith(BASE + "engine/"):
            local = path.removeprefix(BASE + "engine/")
            require(local in files, "missing projected link: " + local)
            return "](" + local + link[len(path):] + ")"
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
    dependencies = {}
    for module in ENGINE:
        folder = "src/" + module + "/"
        require(any(p.startswith(folder) and p.endswith(".cs") for p in files), "empty project: " + module)
        tree = ET.fromstring(files[folder + module + ".csproj"])
        references = []
        for item in tree.iter("ProjectReference"):
            path = posixpath.normpath(folder + item.attrib["Include"].replace(chr(92), "/"))
            require(path in files, "unresolved reference: " + path)
            references.append(posixpath.basename(path).removesuffix(".csproj"))
        references.extend(item.attrib["Include"] for item in tree.iter("PackageReference"))
        dependencies[module] = sorted(references)
    record = dict(source=commit, url=URL, run=run, build=build, blobs=inputs,
                  notices=sorted(NOTICES), engineNotices=sorted(ENGINE_NOTICES | NOTICES),
                  dependencies=dependencies,
                  files={p: sha(data) for p, data in files.items()})
    files["SOURCE.json"] = (json.dumps(record, indent=2, sort_keys=True) + "\n").encode()
    return files


def api(path):
    # One fixed TLS origin. Never follow a redirect or retry with different credentials.
    headers = {"Accept": "application/vnd.github+json", "User-Agent": "Yukiori-sync"}
    if API_TOKEN:
        headers["Authorization"] = "Bearer " + API_TOKEN
    connection = http.client.HTTPSConnection("api.github.com", timeout=60)
    try:
        connection.request("GET", f"/repos/{REPO}/{path}", headers=headers)
        with connection.getresponse() as response:
            require(response.status == 200, f"GitHub metadata HTTP {response.status}")
            return json.load(response)
    finally:
        connection.close()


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
    require(approved(old)[1] == record["run"], "wrong build run")
    repo = args.output.with_name("upstream.git")
    repo.mkdir()
    git(repo, "init", "--bare")
    fetch(repo, old)
    previous = project(repo, old, record["run"])
    verify_tree(".", head, previous)
    files = previous
    if args.action != "check":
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
    # Remove the step credential before spawning any Git subprocess.
    API_TOKEN = os.environ.pop("YUKIORI_METADATA_TOKEN", None)
    if args.action == "export":
        write(args.output, project(args.repo, args.source, args.run))
    else:
        synchronize(args)
