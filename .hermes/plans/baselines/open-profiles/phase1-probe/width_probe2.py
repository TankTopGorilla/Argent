"""Probe v2 (pure python, no product code) — two conventions for the existing
support-width profile, plus the D2/rotation question.

A) PRODUCT convention (contour path): SectionContourMath.SupportWidths =
   rays from the loop AREA CENTROID, w(t) = r(t) + r(t+180).
B) The parent plan's stated quantity: w(t) = extent of the shape in direction t
   = the convex-hull width function (translation invariant).

Run: python3 width_probe2.py
"""
import math

def C_channel(h=80.0, b=35.0, t=8.0):
    return [(0,0),(b,0),(b,t),(t,t),(t,h-t),(b,h-t),(b,h),(0,h)]

def rect(h=80.0, b=35.0):
    return [(0,0),(b,0),(b,h),(0,h)]

def L_angle(a=110.0, t=9.0):
    return [(0,0),(a,0),(a,t),(t,t),(t,a),(0,a)]

def mirror(pts):  return [(-x, y) for x, y in pts]

def shoelace(pts):
    s = 0.0
    for i in range(len(pts)):
        x1, y1 = pts[i]; x2, y2 = pts[(i+1) % len(pts)]
        s += x1*y2 - x2*y1
    return s / 2.0

def area_centroid(pts):
    a = shoelace(pts); cx = cy = 0.0
    for i in range(len(pts)):
        x1, y1 = pts[i]; x2, y2 = pts[(i+1) % len(pts)]
        cr = x1*y2 - x2*y1
        cx += (x1+x2)*cr; cy += (y1+y2)*cr
    return (cx/(6*a), cy/(6*a))

def rot180_about_centroid(pts):
    cx, cy = area_centroid(pts)
    return [(2*cx - x, 2*cy - y) for x, y in pts]

def rot(pts, deg):
    r = math.radians(deg); c, s = math.cos(r), math.sin(r)
    cx, cy = area_centroid(pts)
    return [(cx + (x-cx)*c - (y-cy)*s, cy + (x-cx)*s + (y-cy)*c) for x, y in pts]

def centred(pts):
    cx, cy = area_centroid(pts)
    return [(x-cx, y-cy) for x, y in pts]

def as_set(pts, nd=9): return sorted((round(x, nd), round(y, nd)) for x, y in pts)

def ray_radius(pts, cx, cy, dx, dy):
    """Smallest t>0 with (cx+t*dx, cy+t*dy) on a polygon edge."""
    best = float('inf')
    for i in range(len(pts)):
        x1, y1 = pts[i]; x2, y2 = pts[(i+1) % len(pts)]
        ex, ey = x2-x1, y2-y1
        det = dx*(-ey) - dy*(-ex)
        if abs(det) < 1e-14:
            continue
        rx, ry = x1-cx, y1-cy
        t = (rx*(-ey) - ry*(-ex)) / det
        u = (dx*ry - dy*rx) / det
        if t > 1e-12 and -1e-12 <= u <= 1+1e-12 and t < best:
            best = t
    return best

def widths_centroid(pts, n=360):
    cx, cy = area_centroid(pts)
    out = []
    for i in range(n):
        th = i*2*math.pi/n
        dx, dy = math.cos(th), math.sin(th)
        out.append(ray_radius(pts, cx, cy, dx, dy) + ray_radius(pts, cx, cy, -dx, -dy))
    return out

def widths_hull(pts, n=360):
    out = []
    for i in range(n):
        th = i*2*math.pi/n
        dx, dy = math.cos(th), math.sin(th)
        pr = [x*dx + y*dy for x, y in pts]
        out.append(max(pr) - min(pr))
    return out

def cmp(a, b): return max(abs(x-y) for x, y in zip(a, b))

rc = rect()
analytic = [35*abs(math.cos(i*2*math.pi/360)) + 80*abs(math.sin(i*2*math.pi/360)) for i in range(360)]
print("self-check rect centroid-ray vs analytic 35|cos|+80|sin|: max =",
      round(cmp(widths_centroid(rc), analytic), 12), "mm")

ch, ch120, ang, ang120 = C_channel(), C_channel(h=120.0), L_angle(), L_angle(a=120.0)

print()
print("convention                        centroid-ray max|dw|   hull max|dw|")
rows = [
    ("C80x8 vs itself",                ch,   ch),
    ("C80x8 vs bounding rect 80x35",   ch,   rc),
    ("C80x8 vs mirrored C80x8",        ch,   mirror(ch)),
    ("C80x8 vs C120x8",                ch,   ch120),
    ("L110x110x9 vs L120x120x9",       ang,  ang120),
    ("L110x110x9 vs mirrored L",       ang,  mirror(ang)),
]
for name, p, q in rows:
    print(f"{name:34s} {cmp(widths_centroid(p), widths_centroid(q)):14.4f} mm {cmp(widths_hull(p), widths_hull(q)):12.4f} mm")

print()
print("C80x8 centroid =", tuple(round(v, 6) for v in area_centroid(ch)))
print("C80x8 area     =", shoelace(ch), "mm2   rect area =", shoelace(rc), "mm2")
print("C80x8 w(90deg) centroid-ray =", round(widths_centroid(ch)[90], 3), "  hull =", round(widths_hull(ch)[90], 3))
print("C80x8 centroid-ray vs its own hull profile max|dw| =", round(cmp(widths_centroid(ch), widths_hull(ch)), 3), "mm")
print("perimeter C80x8   =", sum(math.dist(ch[i], ch[(i+1) % len(ch)]) for i in range(len(ch))), "mm")
print("perimeter L110x110x9 =", sum(math.dist(ang[i], ang[(i+1) % len(ang)]) for i in range(len(ang))), "mm")
print("perimeter C120x8  =",
      sum(math.dist(ch120[i], ch120[(i+1) % len(ch120)]) for i in range(len(ch120))), "mm")

print()
print("D2 / rotation question: is a 180 deg. in-plane rotation of the MIRROR a proper isometry")
print("of the original?  (centroid-centred point sets must coincide)")
print("centred(rot180(C80x8)) == centred(mirror(C80x8)) :",
      as_set(centred(rot180_about_centroid(ch))) == as_set(centred(mirror(ch))))
print("centred(rot180(L110x110x9)) == centred(mirror(L110x110x9)) :",
      as_set(centred(rot180_about_centroid(ang))) == as_set(centred(mirror(ang))))
print("centred(rot90(C80x8))  == centred(mirror(C80x8)) :",
      as_set(centred(rot(ch, 90))) == as_set(centred(mirror(ch))))
print("centred(rot90(L110x110x9)) == centred(mirror(L)) :",
      as_set(centred(rot(ang, 90))) == as_set(centred(mirror(ang))))
print("centred(rot180(C80x8)) == centred(C80x8)         :",
      as_set(centred(rot180_about_centroid(ch))) == as_set(centred(ch)))
print("centred(rot180(L110x110x9)) == centred(L)        :",
      as_set(centred(rot180_about_centroid(ang))) == as_set(centred(ang)))
