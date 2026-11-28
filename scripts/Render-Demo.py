"""Compose timestamp-aligned native camera frames without drawing over gameplay."""
import argparse
import bisect
import subprocess
from datetime import datetime
from pathlib import Path

from PIL import Image


def frames(folder):
    files = sorted(folder.glob("*.png"))
    if not files:
        raise ValueError(f"No camera frames in {folder}")
    return [int(p.stem) for p in files], files


def nearest(stream, tick):
    times, paths = stream
    index = bisect.bisect_left(times, tick)
    choices = range(max(0, index - 1), min(len(times), index + 1))
    best = min(choices, key=lambda n: abs(times[n] - tick))
    if abs(times[best] - tick) > 10_000_000:
        raise ValueError(f"Missing camera frame near {tick} at {paths[best]}")
    return paths[best]


def encode(folder, clips, output, bitrate=None):
    rate = 12
    command = ["ffmpeg", "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb24",
               "-s", "1600x450", "-r", str(rate), "-i", "pipe:0", "-an", "-c:v",
               "libx264", "-threads", "3", "-preset", "veryfast", "-crf", "19",
               "-pix_fmt", "yuv420p", "-movflags", "+faststart", str(output)]
    if bitrate:
        strategy = command.index("-crf")
        command[strategy:strategy+2] = ["-b:v", bitrate, "-maxrate", bitrate, "-bufsize", "2M"]
        command[command.index("veryfast")] = "medium"
    streams = [frames(folder / (role + "-frames")) for role in ("host", "guest")]
    with subprocess.Popen(command, stdin=subprocess.PIPE) as proc:
        try:
            for clip in clips:
                marker, offset, length = clip.split(",")
                when = datetime.fromisoformat((folder / marker).read_text().strip())
                base = round((when.timestamp() + float(offset)) * 10_000_000) + 621355968000000000
                for i in range(round(float(length) * rate)):
                    tick = base + round(i / rate * 10_000_000)
                    frame = Image.new("RGB", (1600, 450))
                    for j, stream in enumerate(streams):
                        with Image.open(nearest(stream, tick)) as shot:
                            if shot.size != (800, 450):
                                raise ValueError(f"Unexpected camera size {shot.size}")
                            frame.paste(shot, (800*j, 0))
                    proc.stdin.write(frame.tobytes())
        finally:
            proc.stdin.close()
        if proc.wait():
            raise RuntimeError("ffmpeg failed")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("folder", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("clips", nargs="+", help="signal,offset_seconds,duration_seconds")
    parser.add_argument("--bitrate", help="Optional video bitrate, e.g. 1100k for a long upload")
    args = parser.parse_args()
    encode(args.folder, args.clips, args.output, args.bitrate)
