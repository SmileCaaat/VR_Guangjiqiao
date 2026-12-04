# -*- coding: utf-8 -*-
"""浮船散开：路径规划 + 碰撞检测 + 错峰调度。

输入：当前摆位快照（终点）+ 17:16 并拢基准（FUCHUAN 起点）
输出：SpreadPlan JSON（每船的起点/终点/延时/时长），保证任意两船运动中不相撞。
"""
import json, math, itertools, os

ROOT = r"D:/Unity/Unity_projects/CustomXR_BaseProject"
SNAP = ROOT + "/Assets/CustomXR/Interactions/Puqiao/Data/Snapshots/BoatLayout_20261201_1736.json"
CLOSED = ROOT + "/Assets/CustomXR/Interactions/Puqiao/Data/Fuchuan_CurrentBaseline.json"
OUT = ROOT + "/Assets/CustomXR/Interactions/Puqiao/Data/BoatSpread_Plan.json"

DT = 0.05            # 仿真步长
GROW_TOL = 0.06      # 相比 t=0 时的穿透，允许的额外增量（米）
SPEED = 3.2          # 船速 m/s
MIN_DUR, MAX_DUR = 1.2, 4.2


class Boat:
    def __init__(self, name, group, pos, yaw_deg, hr, hf):
        self.name = name
        self.group = group
        self.yaw = math.radians(yaw_deg)
        self.hr, self.hf = hr, hf
        self.start = pos        # (x, y, z)
        self.end = pos
        self.delay = 0.0
        self.duration = 0.0

    @property
    def dist(self):
        return math.hypot(self.end[0] - self.start[0], self.end[2] - self.start[2])

    def axes(self):
        c, s = math.cos(self.yaw), math.sin(self.yaw)
        return (c, -s), (s, c)

    def pos_at(self, t):
        if self.duration <= 1e-4:
            return self.end
        u = min(1.0, max(0.0, (t - self.delay) / self.duration))
        e = u * u * (3 - 2 * u)          # smoothstep，与 C# 端一致
        return (self.start[0] + (self.end[0] - self.start[0]) * e,
                self.start[1] + (self.end[1] - self.start[1]) * e,
                self.start[2] + (self.end[2] - self.start[2]) * e)


def proj(boat, pos, ax):
    r, f = boat.axes()
    c = pos[0] * ax[0] + pos[2] * ax[1]
    e = boat.hr * abs(r[0] * ax[0] + r[1] * ax[1]) + boat.hf * abs(f[0] * ax[0] + f[1] * ax[1])
    return c - e, c + e


def depth(a, b, pa, pb):
    best = 1e9
    for ax in (a.axes()[0], a.axes()[1], b.axes()[0], b.axes()[1]):
        amin, amax = proj(a, pa, ax)
        bmin, bmax = proj(b, pb, ax)
        o = min(amax, bmax) - max(amin, bmin)
        if o <= 0:
            return 0.0
        best = min(best, o)
    return best


def load():
    snap = json.load(open(SNAP, encoding="utf-8"))
    boats = []
    for g in snap["groups"]:
        for b in g["boats"]:
            boats.append(Boat(b["name"], g["root"], (b["wp"][0], b["wp"][1], b["wp"][2]),
                              b["yaw"], b["halfRight"], b["halfFwd"]))
    by = {(b.group, b.name): b for b in boats}

    closed = json.load(open(CLOSED, encoding="utf-8"))
    n = 0
    for b in closed["boats"]:
        k = ("Guangjiqiao/FUQIAO/FUCHUAN", b["name"])
        if k in by:
            by[k].start = (b["wp"][0], b["wp"][1], b["wp"][2])
            n += 1
    return boats, by, n


def baseline_depths(boats):
    return {(a.name, b.name): depth(a, b, a.start, b.start)
            for a, b in itertools.combinations(boats, 2)}


def conflicts(boats, base):
    """返回 [(i, j, t)]：运动中穿透超过起点基准 + 容差的船对。"""
    out = []
    moving = [b for b in boats if b.duration > 1e-4]
    if len(moving) < 2:
        return out
    tmax = max(b.delay + b.duration for b in moving)
    t = 0.0
    while t <= tmax:
        for a, b in itertools.combinations(moving, 2):
            pa, pb = a.pos_at(t), b.pos_at(t)
            d = depth(a, b, pa, pb)
            key = (a.name, b.name) if (a.name, b.name) in base else (b.name, a.name)
            if d > base.get(key, 0.0) + GROW_TOL:
                out.append((a, b, t, d))
        t += DT
    return out


def schedule(boats, gap=0.0, max_iter=120):
    base = baseline_depths(boats)
    for b in boats:
        if b.dist > 1e-4:
            b.duration = min(MAX_DUR, max(MIN_DUR, b.dist / SPEED))
            b.delay = gap
        else:
            b.duration = 0.0
            b.delay = 0.0

    for it in range(max_iter):
        cs = conflicts(boats, base)
        if not cs:
            return it, 0
        # 取最早的一批冲突，把路径更长（或已延时更少）的那条往后推
        t_min = min(c[2] for c in cs)
        worst = max((c for c in cs if c[2] <= t_min + 0.2), key=lambda c: c[3])
        a, b, _, _ = worst
        victim = a if a.duration >= b.duration else b
        victim.delay += 0.25
    return max_iter, len(conflicts(boats, base))


def main():
    boats, by, matched = load()
    y1 = [b for b in boats if b.group == "Guangjiqiao/YUCHUAN1"]
    y2 = [b for b in boats if b.group == "Guangjiqiao/YUCHUAN2"]
    fc = [b for b in boats if b.group == "Guangjiqiao/FUQIAO/FUCHUAN"]

    # ---------- 阶段 1：左右系泊船 ----------
    it1, left1 = schedule(y1 + y2, gap=0.0)
    ph1_movers = [b for b in y1 + y2 if b.dist > 1e-4]
    dur1 = max([b.delay + b.duration for b in y1 + y2] + [0.0])

    # ---------- 阶段 2：中间浮船 ----------
    it2, left2 = schedule(fc, gap=dur1 + 0.35)
    ph2_movers = [b for b in fc if b.dist > 1e-4]
    end2 = max([b.delay + b.duration for b in fc] + [0.0])

    print(f"起点匹配 {matched} 条")
    print(f"阶段1 YUCHUAN: {len(y1)+len(y2)} 条，需移动 {len(ph1_movers)} 条，耗时 {dur1:.2f}s，迭代 {it1}，残余冲突 {left1}")
    for b in ph1_movers:
        print(f"   {b.name:16s} {b.dist:5.2f} m  delay {b.delay:5.2f} dur {b.duration:4.2f}")
    print(f"阶段2 FUCHUAN: {len(fc)} 条，需移动 {len(ph2_movers)} 条，结束于 {end2:.2f}s，迭代 {it2}，残余冲突 {left2}")
    for b in ph2_movers:
        print(f"   {b.name:16s} {b.dist:5.2f} m  delay {b.delay:5.2f} dur {b.duration:4.2f}")

    plan = {
        "version": 1,
        "capturedAt": "2026-12-01 17:40",
        "note": "起点取自 Fuchuan_CurrentBaseline.json（并拢），终点取自 BoatLayout_20261201_1736.json（散开）",
        "phase1": {"label": "YUCHUAN1/2 先散开", "boats": [
            {"path": f"Guangjiqiao/{'YUCHUAN1' if b in y1 else 'YUCHUAN2'}/{b.name}",
             "name": b.name,
             "sx": round(b.start[0], 4), "sy": round(b.start[1], 4), "sz": round(b.start[2], 4),
             "ex": round(b.end[0], 4), "ey": round(b.end[1], 4), "ez": round(b.end[2], 4),
             "delay": round(b.delay, 3), "duration": round(b.duration, 3),
             "distance": round(b.dist, 3)} for b in y1 + y2]},
        "phase2": {"label": "FUQIAO 浮船散开", "boats": [
            {"path": f"Guangjiqiao/FUQIAO/FUCHUAN/{b.name}", "name": b.name,
             "sx": round(b.start[0], 4), "sy": round(b.start[1], 4), "sz": round(b.start[2], 4),
             "ex": round(b.end[0], 4), "ey": round(b.end[1], 4), "ez": round(b.end[2], 4),
             "delay": round(b.delay, 3), "duration": round(b.duration, 3),
             "distance": round(b.dist, 3)} for b in fc]},
        "totalDuration": round(end2, 3),
    }
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with open(OUT, "w", encoding="utf-8") as f:
        json.dump(plan, f, ensure_ascii=False, indent=2)
    print("\n写出:", OUT)


if __name__ == "__main__":
    main()
