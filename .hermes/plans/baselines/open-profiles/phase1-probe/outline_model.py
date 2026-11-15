"""Model of the planned C# OpenContourIdentity normalisation + comparison, in python,
to get the literal deviations the tests will assert. Nothing here is product code.

normalise(loop):
  1. reject non-finite / <3 points / zero area
  2. force CCW (signed area > 0)
  3. subtract the AREA CENTROID of the loop
  4. arc-length resample to 360 points, anchored at the vertex of maximum +X
     projection (ties within 1e-6 mm broken by maximum +Y)
compare(a, b):
  best over k in [-2, 2] of  max_i |a[i] - b[(i+k) mod 360]|  ; Equivalent iff <= 0.1
"""
import math

N = 360
TOL = 0.1
WINDOW = 2

def C_channel(h=80.0, b=35.0, t=8.0):
    return [(0.0,0.0),(b,0.0),(b,t),(t,t),(t,h-t),(b,h-t),(b,h),(0.0,h)]

def rect(h=80.0, b=35.0):
    return [(0.0,0.0),(b,0.0),(b,h),(0.0,h)]

def L_angle(a=110.0, t=9.0):
    return [(0.0,0.0),(a,0.0),(a,t),(t,t),(t,a),(0.0,a)]

def mirror(pts): return [(-x, y) for x, y in pts]
def translate(pts, dx, dy): return [(x+dx, y+dy) for x, y in pts]
def reverse(pts): return list(reversed(pts))

def shoelace(pts):
    s = 0.0
    for i in range(len(pts)):
        x1, y1 = pts[i]; x2, y2 = pts[(i+1) % len(pts)]
        s += x1*y2 - x2*y1
    return s/2.0

def area_centroid(pts):
    a = shoelace(pts); cx = cy = 0.0
    for i in range(len(pts)):
        x1, y1 = pts[i]; x2, y2 = pts[(i+1) % len(pts)]
        cr = x1*y2 - x2*y1
        cx += (x1+x2)*cr; cy += (y1+y2)*cr
    return (cx/(6*a), cy/(6*a))

def normalise(loop):
    pts = list(loop)
    if shoelace(pts) < 0:
        pts = reverse(pts)
    cx, cy = area_centroid(pts)
    centred = [(x-cx, y-cy) for x, y in pts]
    # anchor: max +X projection, ties (within 1e-6) by max +Y
    m = max(p[0] for p in centred)
    cands = [i for i, p in enumerate(centred) if p[0] >= m - 1e-6]
    start_i = max(cands, key=lambda i: (centred[i][1], -i))
    n = len(centred)
    cum = [0.0]*(n+1)
    for i in range(n):
        cum[i+1] = cum[i] + math.dist(centred[i], centred[(i+1) % n])
    per = cum[n]
    s0 = cum[start_i]
    step = per/N
    out = []
    def point_at(s):
        s = s - per*math.floor(s/per)
        # binary search
        lo, hi = 0, n
        while lo < hi-1:
            mid = (lo+hi)//2
            if cum[mid] <= s: lo = mid
            else: hi = mid
        seg = cum[lo+1] - cum[lo]
        f = 0.0 if seg <= 0 else (s - cum[lo])/seg
        a, b = centred[lo % n], centred[(lo+1) % n]
        return (a[0] + (b[0]-a[0])*f, a[1] + (b[1]-a[1])*f)
    for k in range(N):
        out.append(point_at(s0 + k*step))
    return out, per

def shift_dev(a, b, k):
    m = 0.0
    for i in range(N):
        j = (i+k) % N
        d = max(abs(a[i][0]-b[j][0]), abs(a[i][1]-b[j][1]))
        if d > m: m = d
    return m

def dev(a, b, window=WINDOW):
    return min(shift_dev(a, b, k) for k in range(-window, window+1))

def compare(a, b):
    oa, _ = normalise(a); ob, _ = normalise(b)
    d = dev(oa, ob)
    return ("Equivalent" if d <= TOL else "Different"), d

pairs = [
    ("C80x8 vs itself",                    C_channel(), C_channel()),
    ("C80x8 vs bounding rect 80x35",       C_channel(), rect()),
    ("C80x8 vs mirrored C80x8",            C_channel(), mirror(C_channel())),
    ("C80x8 vs C120x8",                    C_channel(), C_channel(h=120.0)),
    ("L110x110x9 vs L120x120x9",           L_angle(),   L_angle(a=120.0)),
    ("L110x110x9 vs L110x110x9 rot180",    L_angle(),   [(2*55.0-x, 2*59.5-y) for x, y in L_angle()]),
    ("C80x8 vs C80x8 translated (1e3,-5e2)", C_channel(), translate(C_channel(), 1000.0, -500.0)),
    ("C80x8 vs C80x8 rotated vertex list", C_channel(), C_channel()[3:]+C_channel()[:3]),
    ("C80x8 vs C80x8 reversed winding",    C_channel(), reverse(C_channel())),
    ("L110 vs mirrored L110",              L_angle(),   mirror(L_angle())),
]
print(f"{'pair':40s} {'verdict':11s} max|d| mm")
for name, p, q in pairs:
    v, d = compare(p, q)
    print(f"{name:40s} {v:11s} {d:12.6f}")

print()
print("normalisation self-consistency (same loop twice):",
      max(abs(a[0]-b[0]) + abs(a[1]-b[1]) for a, b in zip(normalise(C_channel())[0], normalise(C_channel())[0])))
print("perimeter C80x8 (area-based) =", round(normalise(C_channel())[1], 6))
print("sample step C80x8           =", round(normalise(C_channel())[1]/N, 6), "mm")
print("sample step L110x110x9      =", round(normalise(L_angle())[1]/N, 6), "mm")
print("outline[0] C80x8            =", tuple(round(v, 9) for v in normalise(C_channel())[0][0]))
print("outline[0] mirror C80x8     =", tuple(round(v, 9) for v in normalise(mirror(C_channel()))[0][0]))
