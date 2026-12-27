# SPDX-License-Identifier: MPL-2.0
"""Run only the requested capabilities on an already built EngineHost."""
import argparse
from pathlib import Path
import subprocess


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("dll", type=Path)
    parser.add_argument("--bullet", action="store_true")
    parser.add_argument("--render", type=Path, help="new directory for hardware frames")
    parser.add_argument("--video", nargs=2, metavar=("FFMPEG", "FFPROBE"), type=Path)
    args = parser.parse_args()
    if args.video and not args.render:
        parser.error("--video requires --render")

    def run(mode, *paths, reject=False):
        p = subprocess.run(["dotnet", args.dll, mode, *paths], stdout=subprocess.PIPE,
                           stderr=subprocess.STDOUT, text=True, errors="replace")
        print(p.stdout, end="")
        if reject:
            if p.returncode == 0 or reject not in p.stdout:
                raise RuntimeError(f"Expected rejection: {reject}")
        elif p.returncode or f"PASS {mode}" not in p.stdout.splitlines():
            raise RuntimeError(f"{mode} failed")

    for mode in ("animation", "bepu", "plugin"):
        run(mode)
    if args.bullet:
        run("bullet")
    if not args.render:
        return

    folder = args.render.resolve()
    folder.mkdir(parents=True, exist_ok=False)
    run("render", folder)
    frames = [(folder / f"{i}.rgba").read_bytes() for i in range(5)]
    if any(len(frame) != 128 * 128 * 4 for frame in frames):
        raise RuntimeError("Wrong frame dimensions")
    # The red triangle moves up until it exits the image.
    rows = [[p // 128 for p in range(128 * 128)
             if frame[4*p] > max(frame[4*p + 1], frame[4*p + 2])]
            for frame in frames]
    if not rows[0] or not rows[1] or max(rows[1]) >= max(rows[0]) or rows[-1]:
        raise RuntimeError("Unexpected triangle motion")
    print("PASS pixels")
    if args.video:
        tools = [tool.resolve(strict=True) for tool in args.video]
        run("video", folder, *tools)
        output = folder / "motion.mp4"
        original = output.read_bytes()
        run("video", folder, *tools, reject="Use a new output directory.")
        if not original or output.read_bytes() != original:
            raise RuntimeError("Existing video changed")
        broken = folder / "short"
        broken.mkdir()
        (broken / "0.rgba").write_bytes(frames[0][:-1])
        run("video", broken, *tools, reject="Invalid frame 0.")
        if (broken / "motion.mp4").exists():
            raise RuntimeError("Published a partial video")
        print("PASS output protection")


if __name__ == "__main__":
    main()
