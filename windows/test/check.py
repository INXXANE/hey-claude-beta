import sys
got = {p[0]: list(map(float, p[1:])) for p in (l.split() for l in open(sys.argv[1], encoding="utf-8-sig") if l.strip())}
want = {n: float(s) for n, s in (l.split() for l in open(sys.argv[2]))}
bad = []
if got["trained"][0] < 10: bad.append("training found too few repeats")
for name, score in want.items():
    if abs(got[name][0] - score) > 0.02: bad.append(f"{name}: {got[name][0]} instead of {score}")
    hit = got[name][0] >= 0.25 or got[name][1] >= 0.65
    if name.startswith("yes") and not hit: bad.append(name + " was missed")
    if name.startswith("no") and hit: bad.append(name + " triggered")
print("\n".join(bad) or "detection matches the reference")
sys.exit(bool(bad))
