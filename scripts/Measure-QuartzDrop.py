"""Check the same falling item on both clients against a common clock."""
import csv
import sys
from bisect import bisect_right
from math import dist
from pathlib import Path


def read(folder, role, sender):
    with (folder / f"{role}-{sender}-trajectory.csv").open() as stream:
        return [(int(t), tuple(map(float, point))) for t, *point in csv.reader(stream)]


def measure(folder, sender):
    host = read(folder, "host", sender)
    guest = read(folder, "guest", sender)
    times = [time for time, point in host]
    errors = []
    for time, point in guest:
        i = bisect_right(times, time)
        if 0 < i < len(host):
            ta, left = host[i-1]
            tb, right = host[i]
            ratio = (time-ta)/(tb-ta)
            errors.append(dist(point, tuple(a+ratio*(b-a) for a,b in zip(left, right))))
    if len(errors) < 20 or min(host[-1][0],guest[-1][0])-max(host[0][0],guest[0][0]) < 20_000_000:
        raise ValueError("Insufficient paired observations")
    errors.sort()
    pauses = []
    short_steps = []
    for samples in (host, guest):
        short_steps.extend(dist(a[1],b[1]) for a,b in zip(samples,samples[1:]) if b[0]-a[0] <= 250_000)
        last, point = samples[0]
        for time, current in samples[1:]:
            pauses.append((time-last)/10_000_000)
            if dist(point,current) >= .003:
                last, point = time, current
    p95 = errors[int(.95*(len(errors)-1))]
    print(f"{sender} drop: pairs={len(errors)} p95={p95:.3f}m max={max(errors):.3f}m longestPause={max(pauses):.3f}s maxStepWithin25ms={max(short_steps):.3f}m")
    if p95 > .30 or max(errors) > .60 or max(pauses) > .30 or max(short_steps) > .12:
        raise ValueError("Drop position or motion outside tolerance")


if __name__ == "__main__":
    for sender in ("host", "guest"):
        measure(Path(sys.argv[1]), sender)
