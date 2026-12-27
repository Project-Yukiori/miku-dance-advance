# SPDX-License-Identifier: MPL-2.0
"""Build the engine from this checkout. Keep all build outputs outside it."""
import argparse
import os
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parent


def run(*command, env=None):
    print("+", subprocess.list2cmdline(command), flush=True)
    subprocess.run(command, cwd=ROOT, check=True, env=env)


def bridges(zig, cache):
    for subdir, script, dll in [
        ("rigid", "build-bullet.py", "mmd_bullet.dll"),
        ("soft", "build-bullet-soft.py", "mmd_bullet_soft.dll"),
    ]:
        run(sys.executable, "-B", "scripts/" + script, "--compiler", zig,
            "--output", cache / "native" / subdir / dll)
    folder = cache / "native/mikk"
    folder.mkdir(exist_ok=True, parents=True)
    # Share the dedicated compiler cache with the native plugin fixture.
    zig_cache = cache / "temp/yukiori-zig-probe-cache/global"
    os.environ.update(ZIG_GLOBAL_CACHE_DIR=str(zig_cache), ZIG_LOCAL_CACHE_DIR=str(folder / "local"))
    os.environ["MDA_ZIG_EXE"] = str(zig)
    source = ROOT / "native/Mmd.Modern.Mikktspace"
    run(zig, "cc", "-target", "x86_64-windows-gnu", "-mcpu=baseline", "-std=c99",
        "-O2", "-fno-fast-math", "-shared", source / "mmd_mikktspace.c",
        source / "upstream/mikktspace.c", "-o", folder / "mmd_mikktspace.dll")


def test_soft_input(zig, cache):
    folder = cache / "native/soft-input"
    folder.mkdir(parents=True, exist_ok=True)
    program = folder / "contract.exe"
    # Reuse the soft bridge's C++ runtime cache, separate from the plugin probe.
    run(zig, "c++", "-target", "x86_64-windows-gnu", "-mcpu=baseline", "-std=c++17",
        "-O2", "-fno-fast-math", "-ffp-contract=off", "tests/native/soft_input.cpp", "-o", program,
        env=dict(os.environ, ZIG_LOCAL_CACHE_DIR=str(folder / "local"),
                 ZIG_GLOBAL_CACHE_DIR=str(cache / "native/soft/zig-global")))
    run(program)


def warm_plugin_compiler(zig, cache):
    # Mikk targets a baseline CPU. The plugin fixture uses Zig's host defaults,
    # which can need a different runtime even with the same global cache.
    folder = cache / "native/probe-warmup"
    folder.mkdir(parents=True, exist_ok=True)
    source = folder / "warmup.c"
    source.write_bytes(b"__declspec(dllexport) int warmup(void) { return 0; }\n")
    run(zig, "cc", "-shared", "-O2", "-o", folder / "warmup.dll", source,
        env=dict(os.environ, ZIG_LOCAL_CACHE_DIR=str(folder / "local")))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("cache", type=Path, help="dedicated build directory outside checkout")
    parser.add_argument("--zig", type=Path, help="Zig executable to build all three native bridges")
    parser.add_argument("--config", type=Path, help="optional NuGet.config")
    parser.add_argument("--test", action="store_true")
    args = parser.parse_args()
    cache = args.cache.resolve()
    if cache.is_relative_to(ROOT):
        parser.error("choose a cache outside the source tree")
    cache.mkdir(exist_ok=True, parents=True)
    temp = cache / "temp"
    temp.mkdir(exist_ok=True)
    os.environ.update(TEMP=str(temp), TMP=str(temp), TMPDIR=str(temp),
                      ModernCacheRoot=str(cache), MDA_WORK_ROOT=str(cache / "work"),
                      MMD_FFMPEG_ARTIFACTS=str(cache / "video"))
    if args.zig:
        os.environ["MDA_REQUIRE_NATIVE_PROBE"] = "1"
        zig = args.zig.resolve(strict=True)
        bridges(zig, cache)
        if args.test:
            test_soft_input(zig, cache)
            if os.name == "nt":
                warm_plugin_compiler(zig, cache)
    options = ["--disable-build-servers", "-p:Configuration=Release"]
    for prop, name in [("BulletNativeLibrary", "rigid/mmd_bullet.dll"),
                       ("SoftBodyNativeLibrary", "soft/mmd_bullet_soft.dll"),
                       ("MikktspaceNativeLibrary", "mikk/mmd_mikktspace.dll")]:
        path = cache / "native" / name
        if args.zig and not path.is_file():
            raise FileNotFoundError(path)
        if prop != "MikktspaceNativeLibrary" or path.is_file():
            options.append(f"-p:{prop}={path}")
    config = ["--configfile", args.config.resolve(strict=True)] if args.config else []
    host = "examples/EngineHost/EngineHost.csproj"
    for project in ("Yukiori.slnx", host):
        run("dotnet", "restore", project, "--locked-mode", *config, *options)
        run("dotnet", "build", project, "--no-restore", *options)
    if args.test:
        run(sys.executable, "-I", "-B", "examples/EngineHost/check.py",
            cache / "bin/EngineHost/Release/net10.0/EngineHost.dll", *(["--bullet"] if args.zig else []))
        for project in sorted((ROOT / "tests").glob("Yukiori.*.Tests/*.csproj")):
            run("dotnet", "test", project, "--no-build", "--no-restore", *options,
                "--results-directory", cache / "results", "--logger", "trx")


if __name__ == "__main__":
    main()
