"""Encode two UTC-timestamped game camera recordings on one timeline."""
import argparse
import bisect
import subprocess
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

def frames(folder):
    files = sorted(folder.glob("*.png"))
    return [int(p.stem) for p in files], files

def nearest(stream, tick):
    times, paths = stream
    index = bisect.bisect_left(times, tick)
    candidates = range(max(0, index-1), min(len(times), index+1))
    best = min(candidates, key=lambda n: abs(times[n]-tick))
    if abs(times[best]-tick) > 12_000_000:
        raise ValueError(f"Missing camera frame near {tick} at {paths[best]}")
    return paths[best]

def encode(clips, output):
    rate = 8
    size = (1600, 532)
    font = ImageFont.truetype("C:/Windows/Fonts/segoeui.ttf", 23)
    cmd = ["ffmpeg", "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb24",
           "-s", "1600x532", "-r", str(rate), "-i", "pipe:0", "-an", "-c:v",
           "libx264", "-preset", "fast", "-crf", "21", "-pix_fmt", "yuv420p",
           "-movflags", "+faststart", str(output)]
    with subprocess.Popen(cmd, stdin=subprocess.PIPE) as proc:
        try:
            for folder, marker, begin, duration, caption in clips:
                from datetime import datetime
                when = datetime.fromisoformat((folder/marker).read_text().strip().replace("Z", "+00:00"))
                base = round(when.timestamp()*10_000_000) + 621355968000000000
                streams = [frames(folder/(role+"-frames")) for role in ("host","guest")]
                for i in range(duration*rate):
                    tick = base + round((begin+i/rate)*10_000_000)
                    frame = Image.new("RGB", size, (13, 27, 37))
                    draw = ImageDraw.Draw(frame)
                    for j, name in enumerate(("Хост", "Гость")):
                        with Image.open(nearest(streams[j], tick)) as shot:
                            frame.paste(shot.convert("RGB").resize((800,450)),(800*j,38))
                        draw.text((16+800*j,3), name, font=font, fill="white")
                    draw.text((16,491), caption, font=font, fill="white")
                    proc.stdin.write(frame.tobytes())
        finally:
            proc.stdin.close()
        if proc.wait():
            raise RuntimeError("ffmpeg failed")

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    for arg in ("journey","vehicle","landing","output"):
        parser.add_argument(arg, type=Path)
    parser.add_argument("--trail", type=Path)
    parser.add_argument("--shark", type=Path)
    parser.add_argument("--sanctuary", type=Path)
    a = parser.parse_args()
    clips = [
        (a.landing,"guest-intro-OnExitHangar",-1,4,"Вступление Below Zero на двух клиентах в режиме выживания."),
        (a.landing,"guest-intro-OnPodSkid",-1,4,"Посадка капсулы. На каждом клиенте работает игровая камера."),
        (a.landing,"guest-walked-on-land",-3,3,"После катсцены игроки возвращаются к ходьбе по суше."),
        (a.journey,"guest-swam",-3,3,"Совместный заплыв. Движением управляет игровой мотор."),
        (a.journey,"guest-distant",-3,3,"Разные районы карты. Стартовые точки разнесены тестом."),
        (a.journey,"guest-native-mineral",-2,3,"Гость подбирает естественный минерал в своём районе."),
        (a.vehicle,"guest-entered-hatch",-2,4,"Гость входит на базу через люк."),
        (a.vehicle,"guest-steered-by-input",-3,4,"Гость за рулём «Морехода», хост на борту."),
        (a.vehicle,"host-walked-module-1",-3,4,"Хост перемещается по модулю."),
        (a.vehicle,"host-steered-by-input",-3,4,"За рулём хост. Обе камеры записаны одновременно."),
    ]
    if a.trail:
        clips.append((a.trail,"host-trail-driven",-4,4,"«Полярный лис» на суше. Гость наблюдает за поездкой хоста."))
    if a.shark:
        clips.append((a.shark,"guest-bitten",-3,3,"Акула атакует гостя. Урон регистрирует игра на его клиенте."))
    if a.sanctuary:
        clips.append((a.sanctuary,"guest-sanctuary-playing",16,5,"Сюжетная сцена в Святилище после взаимодействия хоста."))
    encode(clips, a.output)
