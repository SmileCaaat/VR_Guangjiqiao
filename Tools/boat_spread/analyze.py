# -*- coding: utf-8 -*-
"""浮船散开布局/路径分析：OBB 碰撞检测 + 冲突图调度。"""
import json, math, itertools, os

ROOT = r"D:/Unity/Unity_projects/CustomXR_BaseProject"
SNAP = ROOT + "/Assets/CustomXR/Interactions/Puqiao/Data/Snapshots/BoatLayout_20261201_1736.json"
CLOSED = ROOT + "/Assets/CustomXR/Interactions/Puqiao/Data/Fuchuan_CurrentBaseline.json"

CLEAR = 0.20  # 船体之间要求的最小间隙（米）


class Boat:
    def __init__(self, name, group, cx, cz, yaw_deg, hr, hf, y=0.0):
        self.name = name
        self.group = group
        self.start = (cx, cz)
        self.end = (cx, cz)
        self.cur = (cx, cz)
        self.yaw = math.radians(yaw_deg)
        self.hr = hr   # 沿 right 轴的半长
        self.hf = hf   # 沿 forward 轴的半宽
        self.y = y

    def axes(self):
        c, s = math.cos(self.yaw), math.sin(self.yaw)
        return (c, -s), (s, c)   # right(xz), forward(xz)

    def corners(self, pos):
        r, f = self.axes()
        cx, cz = pos
        out = []
        for sr in (-1, 1):
            for sf in (-1, 1):
                out.append((cx + sr * self.hr * r[0] + sf * self.hf * f[0],
                            cz + sr * self.hr * r[1] + sf * self.hf * f[1]))
        return out

    def __repr__(self):
        return self.name


def overlap(a, b, pa=None, pb=None, margin=0.0):
    """SAT：两艘船的 OBB 是否重叠。margin 为额外的间隙要求，>0 时更容易判为冲突。"""
    pa = pa or a.start
    pb = pb or b.start
    ax_a, ax_b = a.axes(), b.axes()
    for axis in (ax_a[0], ax_a[1], ax_b[0], ax_b[1]):
        # 投影区间
        def proj(boat, pos, ax):
            r, f = boat.axes()
            c = pos[0] * ax[0] + pos[1] * ax[1]
            e = boat.hr * abs(r[0] * ax[0] + r[1] * ax[1]) + boat.hf * abs(f[0] * ax[0] + f[1] * ax[1])
            return c - e, c + e
        amin, amax = proj(a, pa, axis)
        bmin, bmax = proj(b, pb, axis)
        if amax + margin <= bmin or bmax + margin <= amin:
            return False
    return True


def depth(a, b, pa=None, pb=None):
    """最小穿透深度（用于报告）"""
    pa = pa or a.start
    pb = pb or b.start
    ax_a, ax_b = a.axes(), b.axes()
    best = 1e9
    for axis in (ax_a[0], ax_a[1], ax_b[0], ax_b[1]):
        def proj(boat, pos, ax):
            r, f = boat.axes()
            c = pos[0] * ax[0] + pos[1] * ax[1]
            e = boat.hr * abs(r[0] * ax[0] + r[1] * ax[1]) + boat.hf * abs(f[0] * ax[0] + f[1] * ax[1])
            return c - e, c + e
        amin, amax = proj(a, pa, axis)
        bmin, bmax = proj(b, pb, axis)
        o = min(amax, bmax) - max(amin, bmin)
        if o <= 0:
            return 0.0
        best = min(best, o)
    return best


def load():
    snap = json.load(open(SNAP, encoding="utf-8"))
    boats, by_name = [], {}
    for g in snap["groups"]:
        for b in g["boats"]:
            boat = Boat(b["name"], g["root"], b["wp"][0], b["wp"][2], b["yaw"],
                        b["halfRight"], b["halfFwd"], b["wp"][1])
            boat.active = b["active"]
            boat.lp = b["lp"]; boat.le = b["le"]; boat.ls = b["ls"]
            boat.path = g["root"] + "/" + b["name"]
            boats.append(boat)
            by_name[(g["root"], b["name"])] = boat

    closed = json.load(open(CLOSED, encoding="utf-8"))
    matched = 0
    for b in closed["boats"]:
        key = ("Guangjiqiao/FUQIAO/FUCHUAN", b["name"])
        if key in by_name:
            by_name[key].start = (b["wp"][0], b["wp"][2])
            matched += 1
    return boats, by_name, matched


if __name__ == "__main__":
    boats, by_name, matched = load()
    print("船只总数:", len(boats), "| 并拢起点匹配:", matched)
    for g in ("Guangjiqiao/YUCHUAN1", "Guangjiqiao/YUCHUAN2", "Guangjiqiao/FUQIAO/FUCHUAN"):
        sub = [b for b in boats if b.group == g]
        xs = [b.end[0] for b in sub]; zs = [b.end[1] for b in sub]
        print(f"  {g.split('/')[-1]:16s} n={len(sub):2d} x[{min(xs):7.2f},{max(xs):7.2f}] z[{min(zs):7.2f},{max(zs):7.2f}]")

    print("\n=== 终点状态两两重叠检查（含 0.2m 间隙要求）===")
    hits = []
    for a, b in itertools.combinations(boats, 2):
        if overlap(a, b, a.end, b.end, CLEAR):
            hits.append((a, b, depth(a, b, a.end, b.end)))
    print("冲突对数:", len(hits))
    for a, b, d in hits:
        print(f"  {a.group.split('/')[-1]}/{a.name}  x  {b.group.split('/')[-1]}/{b.name}  穿透≈{d:.2f} m")

    print("\n=== 起点状态两两重叠检查 ===")
    start_hits = [(a, b) for a, b in itertools.combinations(boats, 2) if overlap(a, b, a.start, b.start, 0.0)]
    print("重叠对数:", len(start_hits))
    same = sum(1 for a, b in start_hits if a.group == b.group == "Guangjiqiao/FUQIAO/FUCHUAN")
    print("  其中 FUCHUAN 内部:", same, "（并拢时船挨船，属正常）")
