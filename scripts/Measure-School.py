"""Compare guest poses with the host at the same UTC instant in a two-client school run."""
import argparse
from bisect import bisect_right
import csv
from collections import defaultdict
from math import dist
from pathlib import Path
from statistics import median


def read(path):
    tracks = defaultdict(list)
    with path.open() as stream:
        for time, identity, *position in csv.reader(stream):
            tracks[identity].append((int(time), tuple(map(float, position))))
    return tracks


def compare(folder):
    host = read(folder / "host-school.csv")
    guest = read(folder / "guest-school.csv")
    errors = []
    counts = {}
    for identity, reference in host.items():
        if max(dist(reference[0][1], pos) for _, pos in reference) < 1:
            raise ValueError(f"Fish {identity} moved less than one metre")
        times = [time for time, _ in reference]
        start, end = times[0] + 30_000_000, times[-1]
        sample_times = [time for time, _ in guest[identity] if start <= time <= end]
        endpoints = [start, *sample_times, end]
        if max(b-a for a,b in zip(endpoints, endpoints[1:])) > 5_000_000:
            raise ValueError(f"Guest lost track of {identity} for over half a second")
        per_fish = []
        for time, position in guest[identity]:
            i = bisect_right(times, time)
            if i == 0 or i >= len(times) or time < times[0] + 30_000_000:
                continue
            left, right = reference[i-1], reference[i]
            if right[0] - left[0] > 4_000_000:
                continue
            alpha = (time - left[0]) / (right[0] - left[0])
            point = tuple(a + alpha*(b-a) for a, b in zip(left[1], right[1]))
            per_fish.append(dist(position, point))
        if per_fish:
            counts[identity] = len(per_fish)
            errors.extend(per_fish)
    if len(host) != 20 or len(counts) != len(host) or min(counts.values()) < 20:
        raise ValueError(f"Insufficient matching observations: {counts}")
    errors.sort()
    p95 = errors[int(.95 * (len(errors)-1))]
    print(f"fish={len(counts)} pairs={len(errors)} "
          f"median={median(errors):.3f}m p95={p95:.3f}m p99={errors[int(.99*(len(errors)-1))]:.3f}m max={max(errors):.3f}m")
    return p95, max(errors)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("folder", type=Path)
    parser.add_argument("--max-p95", type=float, default=.7)
    parser.add_argument("--max-error", type=float, default=1.30)
    args = parser.parse_args()
    p95, worst = compare(args.folder)
    if p95 > args.max_p95 or worst > args.max_error:
        raise SystemExit("Same-instant position error exceeds tolerance")
