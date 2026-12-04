using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace CustomXR.Interactions.EditorTools
{
    /// <summary>
    /// 离线烘焙浮桥开合轨迹（BoatPathData.json）。
    ///
    /// 三件事全在编辑器里算完，运行时零逻辑：
    /// 1. **寻路**：把其它船当成障碍，用 A* 在 0.35 m 网格上给每条船找一条不撞船的路；
    /// 2. **排时序**：YUCHUAN1 / YUCHUAN2 两条线并行，组内严格串行（前一条停稳后一条才动），
    ///    FUQIAO 中间浮船最后走 —— 只有串行，A* 的「其它船不动」这个前提才成立；
    /// 3. **查重叠**：逐帧采样全场景，找出「比两端停稳时更挤」的船对，写成报告。
    ///
    /// 单船动作：原地转到该段航向 → 直线走 → … → 到位原地摆正。
    /// 船头方向必须用 Boathead/Boatstern 反算，因为船头在本体空间有 +X/−X/+Z/−Z 四种。
    /// </summary>
    public static class BoatTrajectoryBaker
    {
        const string DataDir = "Assets/CustomXR/Interactions/Puqiao/Data";
        const string ClosedFile = "BoatLayout_Closed.json";
        const string OpenFile = "BoatLayout_Open.json";
        const string OutFile = "BoatPathData.json";
        const string ReportFile = "Docs/船只轨迹烘焙报告.md";

        // ---------------- 可调参数 ----------------
        const float SailSpeed = 5.5f;        // 巡航速度（m/s）
        const float TurnSpeedDeg = 50f;      // 原地转向角速度（度/秒）
        const float PhaseGap = 1.2f;         // 两侧走完到中间浮船起步
        const float StartDelay = 0.6f;
        const float SampleDt = 0.05f;        // 离线查重叠的采样步长

        const float CellSize = 0.35f;        // 寻路网格
        const float Inflate = 0.12f;         // 障碍膨胀（米），太大会把船包死找不到路
        const float Margin = 26f;            // 网格外扩范围
        const float MinLegLen = 0.35f;       // 短于此的位移并掉
        const float ExitSlack = 0.30f;       // 出库时允许比起点多挤这么多（米）

        // ---- 排时序（折中方案：外侧按玩家顺序逐条走、内侧成组几乎同时起步）----
        // 外侧这几条是整排的头车，它们先离位才有路给里面的船出来，所以必须逐条、有先后；
        // 内侧的几条彼此路线分岔，只要不撞就可以基本同时走，视觉上是一排船一起撑开。
        const int OuterCount = 6;
        const float LeadOuter = 1.0f;        // 外侧相邻两条至少隔这么久起步
        const float LeadInner = 0.15f;       // 内侧几乎同时起步
        // 起步时刻不是拍脑袋给的：逐条算出「最早不会撞到已排好的船」的时刻，
        // 撞不上就立刻走（成组感），撞得上就自动往后排（退化成逐条）。

        const float KeyStepDeg = 12f;        // 转向段关键帧密度
        // 判据只有一个：船体 OBB 之间的间距。>= 0 表示没碰上；负得越多穿得越深。
        // 规划时允许压进 MinClear（船头是尖的，OBB 本来就保守，10 cm 完全看不出来），
        // 这条比「不许比停泊时更挤」松得多 —— 并拢态的船本来就是首尾贴着停的，
        // 拿停泊间距当移动中的下限，等于要求它们分开走，任何一条都动不了。
        // 并拢态本来就有二十来对船是叠着的（首尾相叠，船头是尖的、包围盒很保守，看不出来）。
        // 所以判据不能是「间距必须 >= 0」，那样任何一条船都动不了；也不能是「必须 >= 停泊间距」，
        // 那样等于要求它们分开走。正确的是**取两者更松的那个**：
        //   本来就叠着的船对 —— 允许保持原样，别叠得更深；
        //   本来就分开的船对 —— 允许贴近，但压进去不超过 MinClear。
        const float MinClear = -0.10f;
        const float MaxBaseline = 0.35f;
        const float PenTol = 0.02f;          // 报告里算「穿模」的门槛（米）

        // ---------------- 玩家指定的离位顺序 ----------------
        static readonly string[] OrderYuchuan1 =
        {
            "Boat_04 (1)", "Boat_03 (5)", "Boat_03 (5)", "Boat_06", "Boat_02 (9)", "Boat_03 (6)",
            "Boat_02 (8)", "Boat_02 (7)", "Boat_01", "Boat_02 (6)", "Boat_02 (10)", "Boat_03 (8)",
        };

        static readonly string[] OrderYuchuan2 =
        {
            "Boat_04 (3)", "Boat_03 (2)", "Boat_02 (4)", "Boat_02 (1)", "Boat_02 (3)", "Boat_02 (2)",
            "Boat_06 (1)", "Boat_03 (3)", "Boat_03 (1)", "Boat_01 (1)", "Boat_03 (4)", "Boat_02 (5)", "Boat_04",
        };

        // ---------------- 输出结构 ----------------

        [Serializable] public class PathFile
        {
            public string builtAt;
            public int version = 2;
            public float sampleDt;
            public float totalDuration;
            public float sailSpeed;
            public float turnSpeedDeg;
            public BoatPath[] boats;
        }

        [Serializable] public class BoatPath
        {
            public string group;
            public string name;
            public int dupIndex;
            public float hr, hf, or, of;
            public Key[] keys;
        }

        [Serializable] public class Key
        {
            public float t;
            public float x, y, z;
            public float yaw;
        }

        // ---------------- 内部结构 ----------------

        /// <summary>一段「原地转到 yaw → 直线走到 b」。</summary>
        class Seg
        {
            public Vector3 a, b;
            public float yaw;
            public float tTurnStart, tTurnEnd, tMoveEnd;
        }

        class Item
        {
            public string group, name;
            public int dup;
            public int idx;            // 在 all 里的序号（查基线和查重叠用）
            public Transform tr;
            public Vector3 S, E;
            public float sYaw, eYaw;
            public float yawStart, yawEnd;
            public PuqiaoBoatClearance.Foot foot;
            public Vector3 headLocal;

            public float t0;
            public float tEnd;
            public bool routed;        // 已经排出航线（没排的船在采样里就当静止在起点）
            public float parkDeg;      // 到位后还要原地转多少度
            public bool exitReverse;   // 第一段是「倒车出泊位」：不转向，直接退出去
            public float exitDist;     // 出库那段多长（诊断用）
            public readonly List<Seg> segs = new List<Seg>();
            public readonly List<Key> keys = new List<Key>();
        }

        // ---------------- 入口 ----------------

        [MenuItem("Tools/CustomXR/浮桥/船只/烘焙船只轨迹（离线求解）")]
        public static void Bake()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();

            var closed = Load(ClosedFile);
            var open = Load(OpenFile);
            if (closed == null || open == null) return;

            var openMap = new Dictionary<string, BoatChoreographyBuilder.Boat>();
            foreach (var g in open.groups)
            {
                if (g.boats == null) continue;
                foreach (var b in g.boats) openMap[RowKey(g.root, b)] = b;
            }

            var side1 = new List<Item>();
            var side2 = new List<Item>();
            var mid = new List<Item>();
            int missing = 0;

            foreach (var g in closed.groups)
            {
                if (g.boats == null) continue;
                var bucket = g.root.EndsWith("YUCHUAN1") ? side1
                    : g.root.EndsWith("YUCHUAN2") ? side2
                    : mid;

                foreach (var b in g.boats)
                {
                    if (b == null || !b.active) continue;
                    if (!openMap.TryGetValue(RowKey(g.root, b), out var ob)) { missing++; continue; }

                    var it = new Item
                    {
                        group = g.root,
                        name = b.name,
                        dup = Mathf.Max(1, b.dupIndex),
                        S = new Vector3(b.wp[0], b.wp[1], b.wp[2]),
                        E = new Vector3(ob.wp[0], ob.wp[1], ob.wp[2]),
                        sYaw = b.we[1],
                        eYaw = ob.we[1],
                        yawStart = b.we[1],
                    };

                    it.tr = FindBoat(g.root, b.name, it.dup);
                    if (it.tr == null) { missing++; continue; }
                    it.foot = PuqiaoBoatClearance.Measure(it.tr);
                    it.headLocal = HeadLocal(it.tr);

                    bucket.Add(it);
                }
            }

            SortByOrder(side1, OrderYuchuan1);
            SortByOrder(side2, OrderYuchuan2);
            SortByOrder(mid, null);

            var all = new List<Item>();
            all.AddRange(side1);
            all.AddRange(side2);
            all.AddRange(mid);

            var grid = new Grid(all, CellSize, Inflate, Margin);
            for (int i = 0; i < all.Count; i++) all[i].idx = i;

            // ---------------- 排时序 + 寻路 ----------------
            // 两侧并行，中间浮船等两侧走完。
            float end1 = ScheduleIn(side1, all, StartDelay, grid);
            float end2 = ScheduleIn(side2, all, StartDelay, grid);
            float midStart = Mathf.Max(end1, end2) + PhaseGap;
            float end3 = ScheduleIn(mid, all, midStart, grid);

            float total = Mathf.Max(Mathf.Max(end1, end2), end3) + 0.5f;

            foreach (var it in all) BuildKeys(it, total);

            // ---------------- 离线查重叠 ----------------
            string stats = ScanGaps(all, total, out bool hasIssue);

            // ---------------- 落盘 ----------------
            var file = new PathFile
            {
                builtAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                sampleDt = SampleDt,
                totalDuration = total,
                sailSpeed = SailSpeed,
                turnSpeedDeg = TurnSpeedDeg,
                boats = new BoatPath[all.Count],
            };

            for (int i = 0; i < all.Count; i++)
            {
                var it = all[i];
                file.boats[i] = new BoatPath
                {
                    group = it.group,
                    name = it.name,
                    dupIndex = it.dup,
                    hr = it.foot.hr,
                    hf = it.foot.hf,
                    or = it.foot.or,
                    of = it.foot.of,
                    keys = it.keys.ToArray(),
                };
            }

            string path = Path.Combine(DataDir, OutFile);
            File.WriteAllText(path, JsonUtility.ToJson(file, true));

            int legs = TotalLegs(all);
            var sb = new StringBuilder();
            sb.AppendLine("# 船只轨迹烘焙报告");
            sb.AppendLine();
            sb.AppendLine("- 生成时间：" + file.builtAt);
            sb.AppendLine("- 船数：" + all.Count + "（Y1 " + side1.Count + " / Y2 " + side2.Count + " / FUQIAO " + mid.Count + "）"
                          + (missing > 0 ? "，缺位姿 " + missing : ""));
            sb.AppendLine("- 总时长：" + total.ToString("F1") + " s（航速 " + SailSpeed + " m/s）");
            sb.AppendLine("- 排序：玩家指定的离位顺序（外侧 " + OuterCount + " 条逐条，内侧成组）");
            sb.AppendLine("- 泊位：场景里的 BoatLayout_Open.json（未经任何外推/改动）");
            sb.AppendLine("- 节奏：起步时刻逐条实算，撞得上就自动往后排（外侧间隔 "
                          + LeadOuter.ToString("F2") + " s / 内侧 " + LeadInner.ToString("F2") + " s）");
            sb.AppendLine("- 第一幕：" + StartDelay.ToString("F1") + " ~ " + Mathf.Max(end1, end2).ToString("F1") + " s");
            sb.AppendLine("- 第二幕：" + midStart.ToString("F1") + " ~ " + end3.ToString("F1") + " s");
            sb.AppendLine("- 折点数：" + legs + "（船均 " + (legs / (float)all.Count).ToString("F1") + "）");
            sb.AppendLine("- 出库距离：船均 " + AvgExit(all).ToString("F1") + " m（0 表示四面被堵、只能硬挤）");
            sb.AppendLine("- 到位转向：最大 " + MaxPark(all).ToString("0") + "°（超过 90° 就是原地大掉头，容易扫到邻船）");
            sb.AppendLine("- 求解耗时：" + sw.ElapsedMilliseconds + " ms");
            sb.AppendLine();
            sb.Append("```").AppendLine();
            sb.Append(stats);
            sb.AppendLine("```");

            File.WriteAllText(ReportFile, sb.ToString());
            AssetDatabase.ImportAsset(path);

            Debug.Log(sb.ToString());
            if (hasIssue) Debug.LogWarning("[BoatBaker] 有新增重叠，见 " + ReportFile);
        }

        static int TotalLegs(List<Item> all)
        {
            int n = 0;
            foreach (var it in all) n += it.segs.Count;
            return n;
        }

        static float MaxPark(List<Item> all)
        {
            float m = 0f;
            foreach (var it in all) m = Mathf.Max(m, it.parkDeg);
            return m;
        }

        static float AvgExit(List<Item> all)
        {
            float sum = 0f;
            foreach (var it in all) sum += it.exitDist;
            return all.Count > 0 ? sum / all.Count : 0f;
        }

        /// <summary>两两允许的最小间距：<c>min(两端更挤者, MinClear)</c>。</summary>
        static float[,] Baseline(List<Item> all)
        {
            int n = all.Count;
            var line = new float[n, n];
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++)
                    line[i, j] = line[j, i] = PairAllowed(all[i], all[j]);
            return line;
        }

        static float PairAllowed(Item a, Item b)
        {
            float atStart = GapAt(a, a.S, a.sYaw, b, b.S, b.sYaw);
            float atEnd = GapAt(a, a.E, a.eYaw, b, b.E, b.eYaw);
            return Mathf.Min(Mathf.Min(atStart, atEnd), MinClear);
        }

        /// <summary>
        /// 排一幕：按玩家给的顺序逐条排航线 + 排起步时刻。
        ///
        /// 起步时刻不靠「上一条停稳」这种硬串行，而是逐条问一句
        /// 「我这一整套动作从现在起走，全程会不会比基线更挤？」——
        /// 不会就立刻走（外侧那几条路线分岔，视觉上是一排船陆续撑开），
        /// 会就往后挪 0.1 s 再问。所以它既能给出成组的节奏，又绝不会撞上已经排好的船。
        /// </summary>
        static float ScheduleIn(List<Item> list, List<Item> all, float from, Grid grid)
        {
            var line = Baseline(all);

            // 航线只算一次：它只依赖两端的停泊位，与时刻无关。
            for (int i = 0; i < list.Count; i++)
            {
                var it = list[i];
                BuildRoute(it, grid.FindPath(it, it.S, it.E));
                ShiftRoute(it, from);
            }

            // 起步时刻要**多轮收敛**。只排一遍时，排第 i 条的那一刻，排在它后面的船
            // 还没定时刻，只能当它们停在原地 —— 可内侧那批几乎是同时出发的，
            // 于是规划说没问题、验收却穿进去三米（实测就是这么来的）。
            // 用 Gauss-Seidel：每轮都拿「别人当前的完整排表」重算自己，只往后挪，单调收敛。
            float end = from;
            for (int pass = 0; pass < 3; pass++)
            {
                float cursor = from;
                for (int i = 0; i < list.Count; i++)
                {
                    var it = list[i];
                    float lead = i < OuterCount ? LeadOuter : LeadInner;

                    float start = EarliestClearStart(it, all, line, Mathf.Max(cursor, from));
                    ShiftRoute(it, start);

                    cursor = Mathf.Max(cursor, start + lead);
                    end = Mathf.Max(end, it.tEnd);
                }
            }
            return end;
        }

        /// <summary>从 from 起，找最早一个「全程不比基线更挤」的起步时刻。</summary>
        static float EarliestClearStart(Item it, List<Item> all, float[,] line, float from)
        {
            float dur = it.tEnd - it.t0;                   // 相对时长
            float t = from;

            // 0.1 s 一档往后挪，最多挪 120 s。排太久说明这条船怎么等都躲不开，
            // 那就是航线本身有问题（或者基线太严），要报出来而不是悄悄往后拖。
            for (int guard = 0; guard < 600; guard++, t += 0.1f)
            {
                if (ClearAt(it, dur, all, line, t)) return t;
            }

            Debug.LogWarning("[BoatBaker] " + it.group + "/" + it.name + " dup" + it.dup
                             + " 等不到安全窗口，被迫在 " + from.ToString("F1") + " s 硬走。" + WorstBlock(it, all, line, from));
            return from;
        }

        /// <summary>自身按「相对起步时刻」采样（航线内部用的是绝对时间）。</summary>
        static void SampleRel(Item it, float tt, out Vector3 p, out float yaw)
            => Sample(it, it.t0 + tt, out p, out yaw);

        /// <summary>诊断：这套动作从 start 走，最越线的是哪一对、什么时候。</summary>
        static string WorstBlock(Item it, List<Item> all, float[,] line, float start)
        {
            float dur = it.tEnd - it.t0;
            int steps = Mathf.Max(1, Mathf.CeilToInt(dur / 0.1f));
            float worst = float.MaxValue; string who = "-"; float at = 0f;

            for (int k = 0; k <= steps; k++)
            {
                float tt = dur * k / steps;
                SampleRel(it, tt, out Vector3 p, out float yaw);

                foreach (var o in all)
                {
                    if (o == it || !o.foot.valid || !it.foot.valid) continue;
                    if (Far(it, o)) continue;

                    Sample(o, start + tt, out Vector3 po, out float yo);
                    float over = GapAt(it, p, yaw, o, po, yo) - line[it.idx, o.idx];
                    if (over < worst)
                    {
                        worst = over;
                        who = o.group + "/" + o.name + "（允许 " + line[it.idx, o.idx].ToString("F2")
                              + "，实际 " + (over + line[it.idx, o.idx]).ToString("F2")
                              + (o.routed ? "，该船已排 " + o.t0.ToString("F1") + "~" + o.tEnd.ToString("F1") : "，该船未排")
                              + "）";
                        at = tt;
                    }
                }
            }
            return " 最越线 " + worst.ToString("F2") + " m 对 " + who + " 于自身 t=" + at.ToString("F1") + " s";
        }

        static bool ClearAt(Item it, float dur, List<Item> all, float[,] line, float start)
        {
            int steps = Mathf.Max(1, Mathf.CeilToInt(dur / 0.1f));
            int me = it.idx;

            for (int k = 0; k <= steps; k++)
            {
                float tt = dur * k / steps;
                SampleRel(it, tt, out Vector3 p, out float yaw);

                foreach (var o in all)
                {
                    if (o == it) continue;
                    if (!o.foot.valid || !it.foot.valid) continue;

                    // 两边都离得远就不用算，省掉绝大部分开销
                    if (Far(it, o)) continue;

                    Sample(o, start + tt, out Vector3 po, out float yo);
                    if (GapAt(it, p, yaw, o, po, yo) < line[me, o.idx]) return false;
                }
            }
            return true;
        }

        /// <summary>两条船的出发位与泊位都相距 60 m 以上，可以认为全程不相干。</summary>
        static bool Far(Item a, Item b)
        {
            const float R2 = 60f * 60f;
            return (a.S - b.S).sqrMagnitude > R2 && (a.E - b.E).sqrMagnitude > R2
                   && (a.S - b.E).sqrMagnitude > R2 && (a.E - b.S).sqrMagnitude > R2;
        }

        // ---------------- 折线 → 「转 → 走」的段 ----------------

        static void BuildRoute(Item it, List<Vector3> pts)
        {
            it.segs.Clear();
            it.routed = true;
            it.yawStart = it.sYaw;

            // ---- 折线清理：过短的段并掉，末点强制落在泊位 ----
            var poly = new List<Vector3> { pts[0] };
            for (int i = 1; i < pts.Count; i++)
                if ((pts[i] - poly[poly.Count - 1]).sqrMagnitude > MinLegLen * MinLegLen) poly.Add(pts[i]);
            if (poly.Count < 2) poly.Add(it.E);
            poly[poly.Count - 1] = it.E;

            // ---- 航行朝向：**全程保持出发时的朝向，不调头** ----
            // 判据只有一条：船头或船尾有一个朝着行进方向就行。
            // 船头朝前就是「进」，船尾朝前就是「退」——后退航行同样算朝着行进方向，
            // 所以没必要为了"船头必须对着航线"去原地转身。
            // 这一转的代价极大：船长 7 米，原地转 90° 扫过的圆直径就是 7 米，
            // 而并排泊位里船距只有 1.3 米，必然把两侧邻居整个扫穿（实测 3 米级穿模的主因）。
            //
            // 两端停泊朝向实测最大只差 35°（42 条里只有 6 条超过 5°），这点差角
            // 放到「入库前最后一段」转掉即可 —— 那时船已经在开阔水面，不在库里磨。
            float t = 0f;
            float yaw = it.sYaw;

            // 先把「直行」段收集起来（时间轴最后统一填），好留位置插入那一次转向。
            var legs = new List<Seg>();
            Vector3 cur = poly[0];

            // ---- ① 出库：保持朝向直退 / 直进 ----
            if (poly.Count > 2)
            {
                legs.Add(new Seg { a = cur, b = poly[1], yaw = yaw });
                cur = poly[1];
            }

            // ---- ② 沿折线平移：朝向锁死，不随折线摆动 ----
            int start = poly.Count > 2 ? 2 : 1;
            for (int i = start; i < poly.Count; i++)
            {
                Vector3 next = poly[i];
                if ((next - cur).magnitude < MinLegLen) continue;
                legs.Add(new Seg { a = cur, b = next, yaw = yaw });
                cur = next;
            }

            // ---- ③ 入库前转正：只转「出发朝向 → 泊位朝向」这一小角 ----
            float yawEnd = Toward(yaw, it.eYaw);
            it.parkDeg = Mathf.Abs(Mathf.DeltaAngle(yaw, yawEnd));

            if (it.parkDeg > 0.5f)
            {
                if (legs.Count > 0)
                {
                    // 插在最后一段之前：先转正，再直行入库
                    var lastLeg = legs[legs.Count - 1];
                    lastLeg.yaw = yawEnd;
                    legs.Insert(legs.Count - 1, new Seg { a = lastLeg.a, b = lastLeg.a, yaw = yawEnd });
                }
                else
                {
                    legs.Add(new Seg { a = it.S, b = it.S, yaw = yawEnd });
                }
            }

            // ---- ④ 统一填时间轴：原地转向按角速度算，直行按航速算 ----
            float travelYaw = it.sYaw;
            foreach (var seg in legs)
            {
                float dist = (seg.b - seg.a).magnitude;

                if (dist < 1e-4f)                       // 原地转向
                {
                    float dur = Mathf.Abs(Mathf.DeltaAngle(travelYaw, seg.yaw)) / TurnSpeedDeg;
                    seg.tTurnStart = t;
                    seg.tTurnEnd = t + dur;
                    seg.tMoveEnd = t + dur;
                    t += dur;
                }
                else                                    // 直行
                {
                    float dur = dist / SailSpeed;
                    seg.tTurnStart = t;
                    seg.tTurnEnd = t;
                    seg.tMoveEnd = t + dur;
                    t += dur;
                }

                travelYaw = seg.yaw;
                it.segs.Add(seg);
            }

            it.yawEnd = travelYaw;
            it.tEnd = t;

            if (it.segs.Count == 0)
            {
                it.segs.Add(new Seg
                {
                    a = it.S, b = it.S, yaw = yawEnd,
                    tTurnStart = 0f, tTurnEnd = 1e-3f, tMoveEnd = 1e-3f,
                });
                it.yawEnd = yawEnd;
                it.tEnd = 1e-3f;
            }
        }

        /// <summary>把整条航线平移到 start 起步。按**增量**平移，可以反复调用来重排时刻。</summary>
        static void ShiftRoute(Item it, float start)
        {
            float d = start - it.t0;
            foreach (var s in it.segs)
            {
                s.tTurnStart += d;
                s.tTurnEnd += d;
                s.tMoveEnd += d;
            }
            it.tEnd += d;
            it.t0 = start;
        }

        static float Toward(float from, float target) => from + Mathf.DeltaAngle(from, target);

        /// <summary>「船头朝 dir」对应的 Transform yaw（船头方向因船而异，必须反算）。</summary>
        static float YawFor(Item it, Vector3 dir)
        {
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f) return it.sYaw;

            Vector3 fwd = Quaternion.LookRotation(dir.normalized, Vector3.up)
                          * Quaternion.Inverse(Quaternion.LookRotation(it.headLocal, Vector3.up))
                          * Vector3.forward;
            return Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
        }

        // ---------------- 关键帧 ----------------

        static void BuildKeys(Item it, float total)
        {
            it.keys.Clear();

            AddKey(it, 0f, it.S, it.yawStart);

            float yawPrev = it.yawStart;
            Vector3 posPrev = it.S;

            foreach (var s in it.segs)
            {
                if (s.tTurnStart > 0.01f) AddKey(it, s.tTurnStart, posPrev, yawPrev);

                float deg = Mathf.Abs(Mathf.DeltaAngle(yawPrev, s.yaw));
                if (deg > 0.05f && s.tTurnEnd - s.tTurnStart > 1e-4f)
                {
                    int n = Mathf.Max(1, Mathf.CeilToInt(deg / KeyStepDeg));
                    for (int k = 1; k <= n; k++)
                    {
                        float u = (float)k / n;
                        AddKey(it, Mathf.Lerp(s.tTurnStart, s.tTurnEnd, u), s.a,
                               Mathf.LerpUnclamped(yawPrev, s.yaw, u));
                    }
                }
                else
                {
                    AddKey(it, s.tTurnStart, s.a, s.yaw);
                }

                if (s.tMoveEnd - s.tTurnEnd > 0.01f)
                {
                    AddKey(it, s.tTurnEnd, s.a, s.yaw);
                    AddKey(it, s.tMoveEnd, s.b, s.yaw);
                }

                yawPrev = s.yaw;
                posPrev = s.b;
            }

            AddKey(it, Mathf.Max(total, it.tEnd), it.E, it.yawEnd);
        }

        static void AddKey(Item it, float t, Vector3 p, float yaw)
        {
            if (it.keys.Count > 0 && Mathf.Abs(it.keys[it.keys.Count - 1].t - t) < 1e-3f)
            {
                var last = it.keys[it.keys.Count - 1];
                last.x = p.x; last.y = p.y; last.z = p.z; last.yaw = yaw;
                return;
            }

            it.keys.Add(new Key { t = t, x = p.x, y = p.y, z = p.z, yaw = yaw });
        }

        /// <summary>按段求 t 时的位姿（与关键帧同样的线性插值）。</summary>
        static void Sample(Item it, float t, out Vector3 p, out float yaw)
        {
            if (!it.routed) { p = it.S; yaw = it.sYaw; return; }
            if (t <= it.t0) { p = it.S; yaw = it.yawStart; return; }

            float yawPrev = it.yawStart;

            foreach (var s in it.segs)
            {
                if (t < s.tTurnEnd)
                {
                    p = s.a;
                    yaw = Mathf.LerpUnclamped(yawPrev, s.yaw, (t - s.tTurnStart) / Mathf.Max(1e-4f, s.tTurnEnd - s.tTurnStart));
                    return;
                }
                if (t < s.tMoveEnd)
                {
                    p = Vector3.Lerp(s.a, s.b, (t - s.tTurnEnd) / Mathf.Max(1e-4f, s.tMoveEnd - s.tTurnEnd));
                    yaw = s.yaw;
                    return;
                }
                yawPrev = s.yaw;
            }

            p = it.E;
            yaw = it.yawEnd;
        }

        // ---------------- 寻路网格 + A* ----------------

        class Grid
        {
            readonly List<Item> items;
            readonly float cell;
            int goalCell = -1;      // 终点格：即使被邻船压着也放行
            readonly float x0, z0;
            readonly int w, h;
            readonly byte[] blocked;

            // A* 的工作缓冲：每艘船都要跑一次，反复 new 会产出几十 MB 垃圾并拖慢编辑器
            readonly float[] gScore;
            readonly int[] came;

            static readonly int[] DX = { 1, -1, 0, 0, 1, 1, -1, -1 };
            static readonly int[] DZ = { 0, 0, 1, -1, 1, -1, 1, -1 };
            static readonly float[] DC = { 1f, 1f, 1f, 1f, 1.4142f, 1.4142f, 1.4142f, 1.4142f };

            public Grid(List<Item> all, float cellSize, float inflateMeters, float margin)
            {
                items = all;
                cell = cellSize;

                float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
                foreach (var it in all)
                {
                    minX = Mathf.Min(minX, Mathf.Min(it.S.x, it.E.x));
                    maxX = Mathf.Max(maxX, Mathf.Max(it.S.x, it.E.x));
                    minZ = Mathf.Min(minZ, Mathf.Min(it.S.z, it.E.z));
                    maxZ = Mathf.Max(maxZ, Mathf.Max(it.S.z, it.E.z));
                }

                x0 = minX - margin; z0 = minZ - margin;
                w = Mathf.CeilToInt((maxX - minX + margin * 2f) / cell) + 2;
                h = Mathf.CeilToInt((maxZ - minZ + margin * 2f) / cell) + 2;
                blocked = new byte[w * h];
                gScore = new float[w * h];
                came = new int[w * h];
            }

            int IX(float x) => Mathf.Clamp(Mathf.RoundToInt((x - x0) / cell), 0, w - 1);
            int IZ(float z) => Mathf.Clamp(Mathf.RoundToInt((z - z0) / cell), 0, h - 1);

            /// <summary>
            /// 把除 self 之外**所有船的两处停泊位姿**都标成障碍：出发位 和 泊位。
            ///
            /// 取并集是这套离线方案的关键：只要航线不穿过任何一条船的任何一处停泊位置，
            /// 那么任何时刻别人要么还在原地、要么已经停好，都不可能被这条航线扫到。
            /// 空间上「绝对不碰静止的船」，剩下的冲突就只有「两船同时在动」，交给排时序退让。
            /// </summary>
            void Rebuild(Item self, float inflateMeters)
            {
                Array.Clear(blocked, 0, blocked.Length);

                foreach (var it in items)
                {
                    if (it == self) continue;
                    if (!it.foot.valid) continue;

                    Block(it, it.S, it.sYaw, inflateMeters);
                    // 泊位用更小的膨胀：并拢态的出口本来就窄，按出发位那套膨胀会把自家门口也堵死
                    Block(it, it.E, it.eYaw, inflateMeters * 0.5f);
                }
            }

            void Block(Item it, Vector3 p, float yaw, float inflateMeters)
            {
                float r = yaw * Mathf.Deg2Rad;
                float cr = Mathf.Cos(r), sr = Mathf.Sin(r);

                float ext = Mathf.Max(it.foot.hr, it.foot.hf) + 1.5f;

                int gx0 = IX(p.x - ext), gx1 = IX(p.x + ext);
                int gz0 = IZ(p.z - ext), gz1 = IZ(p.z + ext);

                for (int gx = gx0; gx <= gx1; gx++)
                {
                    float px = x0 + gx * cell;
                    int baseIdx = gx * h;
                    for (int gz = gz0; gz <= gz1; gz++)
                    {
                        if (blocked[baseIdx + gz] != 0) continue;

                        float pz = z0 + gz * cell;
                        float dx = px - p.x, dz = pz - p.z;
                        float lr = dx * cr - dz * sr;
                        float lf = dx * sr + dz * cr;

                        if (Mathf.Abs(lr - it.foot.or) < it.foot.hr + inflateMeters &&
                            Mathf.Abs(lf - it.foot.of) < it.foot.hf + inflateMeters)
                            blocked[baseIdx + gz] = 1;
                    }
                }
            }

            bool Free(int gx, int gz)
            {
                if (gx < 0 || gx >= w || gz < 0 || gz >= h) return false;
                int i = gx * h + gz;
                if (i == goalCell) return true;      // 终点格即使被邻船压着也允许进
                return blocked[i] == 0;
            }

            /// <summary>网格上的视线检查：a 到 b 之间有没有障碍。</summary>
            bool Clear(Vector3 a, Vector3 b)
            {
                float dist = new Vector2(b.x - a.x, b.z - a.z).magnitude;
                int steps = Mathf.Max(1, Mathf.CeilToInt(dist / (cell * 0.6f)));
                for (int i = 0; i <= steps; i++)
                {
                    Vector3 p = Vector3.Lerp(a, b, (float)i / steps);
                    if (!Free(IX(p.x), IZ(p.z))) return false;
                }
                return true;
            }

            /// <summary>给一条船算路径，返回折线（含起点和终点）。</summary>
            public List<Vector3> FindPath(Item self, Vector3 s, Vector3 e)
            {
                self.exitReverse = false;
                self.exitDist = 0f;

                var pts = new List<Vector3> { s };

                // 先沿**船长方向**退出泊位：船身前后是最窄的方向（船宽 1.4 m vs 船长 7 m），
                // 并拢态是首尾相接的，只有沿这个方向退出才不会横着扫到两边的船。
                // 这一步用真实 OBB 判「不比起点更挤」，比质点栅格准得多。
                Rebuild(self, Inflate);
                Vector3 exit = ExitPoint(self, s, e, out bool rev);
                self.exitReverse = rev;
                self.exitDist = (exit - s).magnitude;
                if ((exit - s).sqrMagnitude > 0.04f) pts.Add(exit);

                goalCell = IX(e.x) * h + IZ(e.z);

                // 目标格被邻船压死时 A* 到不了 —— 依次放松膨胀再试。
                // **绝不能退回直线兜底**：直线穿过整排船就是之前那些 2 米级穿模的真正来源。
                var mid = AStar(exit, e);
                if (mid.Count == 0) { Rebuild(self, Inflate * 0.5f); mid = AStar(exit, e); }
                if (mid.Count == 0)
                {
                    goalCell = -1;
                    Vector3 near = NearestFree(e);
                    mid = AStar(exit, near);
                    if (mid.Count == 0) { mid = new List<Vector3>(); LogStuck(self); }
                }

                if (mid.Count > 0)
                {
                    if ((mid[0] - exit).sqrMagnitude > 0.04f) pts.Add(mid[0]);
                    pts.AddRange(mid);
                }

                pts.Add(e);

                // A* 的格点只有 x/z（y 一律填 0）。直接拿来当航点会让船在半路「沉」到 y=0，
                // 所以按点在折线上的进度把 y 从起点补到终点。
                for (int i = 0; i < pts.Count; i++)
                {
                    float u = pts.Count > 1 ? i / (float)(pts.Count - 1) : 0f;
                    Vector3 q = pts[i];
                    q.y = Mathf.Lerp(s.y, e.y, u);
                    pts[i] = q;
                }

                return Smooth(pts);
            }

            /// <summary>离 p 最近的空格子（A* 目标被占时用）。</summary>
            Vector3 NearestFree(Vector3 p)
            {
                int cx = IX(p.x), cz = IZ(p.z);
                for (int r = 1; r < 40; r++)
                {
                    for (int dx = -r; dx <= r; dx++)
                        for (int dz = -r; dz <= r; dz++)
                        {
                            if (Mathf.Abs(dx) != r && Mathf.Abs(dz) != r) continue;
                            if (!Free(cx + dx, cz + dz)) continue;
                            return new Vector3(x0 + (cx + dx) * cell, p.y, z0 + (cz + dz) * cell);
                        }
                }
                return p;
            }

            static void LogStuck(Item it)
            {
                Debug.LogWarning("[BoatBaker] " + it.group + "/" + it.name + " dup" + it.dup
                                 + " 找不到航路，按直线收尾（会穿模），请检查网格范围");
            }

            void ResetGoal() => goalCell = -1;

            /// <summary>
            /// 沿 ±船长方向找最远的「退得出去」的点。
            /// 先按不压到任何人的停泊位找；一条都退不出来（并拢态就是这样）才放宽
            /// <see cref="ExitSlack"/>，容许这一小段比停泊时更挤 —— 不让这一步，船永远出不了库。
            /// </summary>
            Vector3 ExitPoint(Item self, Vector3 s, Vector3 e, out bool reverse)
            {
                reverse = false;

                Vector3 head = Quaternion.Euler(0f, self.sYaw, 0f) * self.headLocal;
                head.y = 0f;
                if (head.sqrMagnitude < 1e-6f) return s;
                head.Normalize();

                Vector3 toGoal = e - s;
                toGoal.y = 0f;
                bool hasGoal = toGoal.sqrMagnitude > 1e-4f;

                for (int pass = 0; pass < 2; pass++)
                {
                    float slack = pass == 0 ? 0f : ExitSlack;

                    Vector3 best = s;
                    float bestScore = float.NegativeInfinity;
                    bool bestRev = false;

                    for (int k = 0; k < 2; k++)
                    {
                        Vector3 dir = k == 0 ? head : -head;
                        float len = 0f;

                        for (float d = 2f; d <= 12f; d += 2f)
                        {
                            if (!NotTighter(self, s + dir * d, self.sYaw, s, slack)) break;
                            len = d;
                        }

                        // 只按「能退多远」排，目标方向的权重压得很小 —— 否则会为了少绕一点
                        // 去选一个压着邻居的方向，"别撞"永远优先于"抄近路"。
                        float bonus = hasGoal ? Vector3.Dot(dir, toGoal.normalized) * 0.4f : 0f;
                        if (len + bonus > bestScore)
                        {
                            bestScore = len + bonus;
                            best = s + dir * len;
                            bestRev = k == 1;
                        }
                    }

                    if (bestScore > 0.01f)
                    {
                        // 后退方向（−船长）就是要倒车：不转向，直接退，船身扫过面积最小。
                        reverse = bestRev && (best - s).sqrMagnitude > 0.04f;
                        return best;
                    }
                }
                return s;
            }

            bool NotTighter(Item self, Vector3 p, float yaw, Vector3 s, float slack)
            {
                foreach (var o in items)
                {
                    if (o == self || !o.foot.valid) continue;

                    float allowed = PairAllowed(self, o) - slack;
                    if (GapAt(self, p, yaw, o, o.S, o.sYaw) < allowed) return false;
                    if (GapAt(self, p, yaw, o, o.E, o.eYaw) < allowed) return false;
                }
                return true;
            }

            List<Vector3> AStar(Vector3 s, Vector3 e)
            {
                int sgx = IX(s.x), sgz = IZ(s.z);
                int egx = IX(e.x), egz = IZ(e.z);

                int start = sgx * h + sgz;
                int goal = egx * h + egz;

                for (int i = 0; i < gScore.Length; i++) { gScore[i] = float.MaxValue; came[i] = -1; }

                var open = new MinHeap();
                gScore[start] = 0f;
                came[start] = start;
                open.Push(start, Heur(sgx, sgz, egx, egz));

                while (open.Count > 0)
                {
                    int cur = open.Pop();
                    if (cur == goal) break;

                    int cx = cur / h, cz = cur % h;

                    for (int k = 0; k < 8; k++)
                    {
                        int nx = cx + DX[k], nz = cz + DZ[k];
                        if (!Free(nx, nz)) continue;

                        // 斜着走要求两侧都空，免得船从两条船的缝里穿角
                        if (DX[k] != 0 && DZ[k] != 0 && (!Free(cx + DX[k], cz) || !Free(cx, cz + DZ[k])))
                            continue;

                        int ni = nx * h + nz;
                        float ng = gScore[cur] + DC[k];
                        if (ng >= gScore[ni]) continue;

                        gScore[ni] = ng;
                        came[ni] = cur;
                        open.Push(ni, ng + Heur(nx, nz, egx, egz));
                    }
                }

                if (came[goal] < 0) return new List<Vector3>();

                var rev = new List<Vector3>();
                int c = goal;
                int guard = 0;
                while (c != start && guard++ < w * h)
                {
                    rev.Add(new Vector3(x0 + (c / h) * cell, 0f, z0 + (c % h) * cell));
                    int prev = came[c];
                    if (prev < 0) break;
                    c = prev;
                }
                rev.Reverse();
                return rev;
            }

            static float Heur(int ax, int az, int bx, int bz)
            {
                float dx = ax - bx, dz = az - bz;
                return Mathf.Sqrt(dx * dx + dz * dz);
            }

            /// <summary>贪心拉直：从当前点直接连到「还看得见的最远点」，把折点数压到最少。</summary>
            List<Vector3> Smooth(List<Vector3> raw)
            {
                // 栅格路径有几百上千个点，直接拉直是 O(n²)×采样，慢到能把编辑器卡住。
                // 先按 4 个点抽稀，再把回溯窗口限制在 120 个点（≈42 m），够用了。
                var sparse = new List<Vector3> { raw[0] };
                for (int i = 4; i < raw.Count - 1; i += 4) sparse.Add(raw[i]);
                if (raw.Count > 1) sparse.Add(raw[raw.Count - 1]);

                var outp = new List<Vector3> { sparse[0] };
                int at = 0;
                int guard = 0;

                while (at < sparse.Count - 1 && guard++ < sparse.Count)
                {
                    int best = at + 1;
                    int limit = Mathf.Min(sparse.Count - 1, at + 120);
                    for (int j = limit; j > at + 1; j--)
                    {
                        if (Clear(sparse[at], sparse[j])) { best = j; break; }
                    }
                    outp.Add(sparse[best]);
                    at = best;
                }
                return outp;
            }
        }

        /// <summary>极简二叉最小堆（A* 的开放表）。</summary>
        class MinHeap
        {
            readonly List<int> ids = new List<int>();
            readonly List<float> keys = new List<float>();

            public int Count => ids.Count;

            public void Push(int id, float key)
            {
                ids.Add(id); keys.Add(key);
                int i = ids.Count - 1;
                while (i > 0)
                {
                    int p = (i - 1) >> 1;
                    if (keys[p] <= keys[i]) break;
                    Swap(p, i); i = p;
                }
            }

            public int Pop()
            {
                int top = ids[0];
                int last = ids.Count - 1;
                ids[0] = ids[last]; keys[0] = keys[last];
                ids.RemoveAt(last); keys.RemoveAt(last);

                int i = 0;
                while (true)
                {
                    int l = i * 2 + 1, r = l + 1, m = i;
                    if (l < ids.Count && keys[l] < keys[m]) m = l;
                    if (r < ids.Count && keys[r] < keys[m]) m = r;
                    if (m == i) break;
                    Swap(i, m); i = m;
                }
                return top;
            }

            void Swap(int a, int b)
            {
                int ti = ids[a]; ids[a] = ids[b]; ids[b] = ti;
                float tf = keys[a]; keys[a] = keys[b]; keys[b] = tf;
            }
        }

        // ---------------- 离线重叠检查 ----------------

        class PairStat
        {
            public int i, j;
            public float depth, atTime, gap;   // depth = 穿模深度（-间距），正数才是穿进去
            public int frames;
        }

        /// <summary>
        /// 事后验收：逐帧采样全场景，统计**船体互相穿进去多深**。
        /// 判据统一成「OBB 间距 &lt; 0 就是穿了」，不再拿停泊间距当参照 —— 并拢态本来
        /// 就有二十来对是贴着的，用相对基线衡量会把「本来就贴着」也算成新增重叠。
        /// </summary>
        static string ScanGaps(List<Item> all, float total, out bool hasIssue)
        {
            hasIssue = false;
            int n = all.Count;

            var pos = new Vector3[n];
            var yaw = new float[n];
            int frames = Mathf.Max(1, Mathf.CeilToInt(total / SampleDt));

            float worstDepth = 0f, worstTime = 0f;
            string worstPair = "";
            int penFrames = 0, deepFrames = 0;
            float closest = float.MaxValue;

            var byPair = new Dictionary<long, PairStat>();

            for (int f = 0; f <= frames; f++)
            {
                float t = f * SampleDt;
                for (int i = 0; i < n; i++) Sample(all[i], t, out pos[i], out yaw[i]);

                bool anyPen = false, anyDeep = false;

                for (int i = 0; i < n; i++)
                    for (int j = i + 1; j < n; j++)
                    {
                        Vector3 d = pos[i] - pos[j];
                        d.y = 0f;
                        if (d.sqrMagnitude > 400f) continue;

                        float g = GapAt(all[i], pos[i], yaw[i], all[j], pos[j], yaw[j]);
                        if (g < closest) closest = g;

                        float depth = -g;
                        if (depth > PenTol)
                        {
                            anyPen = true;
                            if (depth > worstDepth)
                            {
                                worstDepth = depth;
                                worstPair = Name(all[i]) + " ↔ " + Name(all[j]);
                                worstTime = t;
                            }

                            long k = ((long)Mathf.Min(i, j) << 32) | (uint)Mathf.Max(i, j);
                            if (!byPair.TryGetValue(k, out var ps))
                            {
                                ps = new PairStat { i = i, j = j };
                                byPair[k] = ps;
                            }
                            ps.frames++;
                            if (depth > ps.depth) { ps.depth = depth; ps.atTime = t; ps.gap = g; }
                        }

                        if (depth > 0.5f) anyDeep = true;
                    }

                if (anyPen) penFrames++;
                if (anyDeep) deepFrames++;
            }

            var sb = new StringBuilder();
            sb.AppendLine("重叠检查（判据：船体 OBB 间距 < 0 即穿模，门槛 " + PenTol.ToString("F2") + " m）");
            sb.AppendLine("  采样帧：" + (frames + 1) + "（步长 " + SampleDt.ToString("F2") + " s）");
            sb.AppendLine("  有穿模的帧：" + penFrames + "（" + (100f * penFrames / (frames + 1)).ToString("F1") + "%）");
            sb.AppendLine("  穿进 >0.5 m 的帧：" + deepFrames);
            sb.AppendLine("  全程最小间距：" + closest.ToString("F2") + " m");

            if (byPair.Count == 0)
            {
                sb.AppendLine("  结果：全程没有一对船穿模");
                return sb.ToString();
            }

            hasIssue = worstDepth > 0.35f;
            sb.AppendLine("  穿模船对：" + byPair.Count + " 对，最深 " + worstDepth.ToString("F2")
                          + " m（" + worstPair + " @ " + worstTime.ToString("F1") + " s）");

            var list = new List<PairStat>(byPair.Values);
            list.Sort((a, b) => b.depth.CompareTo(a.depth));

            sb.AppendLine("  最深的 12 对：");
            for (int k = 0; k < Mathf.Min(12, list.Count); k++)
            {
                var ps = list[k];
                sb.AppendLine(string.Format("    {0,5:F2} m  {1,-14} dup{2}  ↔  {3,-14} dup{4}   （{5:F1} s，{6} 帧）",
                    ps.depth, all[ps.i].name, all[ps.i].dup, all[ps.j].name, all[ps.j].dup,
                    ps.atTime, ps.frames));
            }

            return sb.ToString();
        }

        static string Name(Item it)
        {
            string g = it.group;
            int k = g.LastIndexOf('/');
            return (k >= 0 ? g.Substring(k + 1) : g) + "/" + it.name;
        }

        // ---------------- 几何 ----------------

        static Vector2 Right(float yawDeg)
        {
            float r = yawDeg * Mathf.Deg2Rad;
            return new Vector2(Mathf.Cos(r), -Mathf.Sin(r));
        }

        static Vector2 Fwd(float yawDeg)
        {
            float r = yawDeg * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(r), Mathf.Cos(r));
        }

        static Vector2 Center(Item it, Vector3 p, float yawDeg)
            => new Vector2(p.x, p.z) + Right(yawDeg) * it.foot.or + Fwd(yawDeg) * it.foot.of;

        static float GapAt(Item a, Vector3 pa, float ya, Item b, Vector3 pb, float yb)
        {
            if (!a.foot.valid || !b.foot.valid) return 999f;

            Vector2 ra = Right(ya), wa = Fwd(ya);
            Vector2 rb = Right(yb), wb = Fwd(yb);
            Vector2 d = Center(b, pb, yb) - Center(a, pa, ya);

            float best = float.MinValue;
            for (int k = 0; k < 4; k++)
            {
                Vector2 axis = k == 0 ? ra : k == 1 ? wa : k == 2 ? rb : wb;

                float ea = Mathf.Abs(Vector2.Dot(ra, axis)) * a.foot.hr + Mathf.Abs(Vector2.Dot(wa, axis)) * a.foot.hf;
                float eb = Mathf.Abs(Vector2.Dot(rb, axis)) * b.foot.hr + Mathf.Abs(Vector2.Dot(wb, axis)) * b.foot.hf;

                float gap = Mathf.Abs(Vector2.Dot(d, axis)) - (ea + eb);
                if (gap > best) best = gap;
            }
            return best;
        }

        // ---------------- 场景查询 ----------------

        static Transform FindBoat(string rootPath, string name, int dupIndex)
        {
            var root = GameObject.Find(rootPath);
            if (root == null) return null;
            int seen = 0;
            foreach (Transform t in root.transform)
            {
                if (t.name != name) continue;
                seen++;
                if (seen == Mathf.Max(1, dupIndex)) return t;
            }
            return null;
        }

        static Vector3 HeadLocal(Transform boat)
        {
            var head = boat.Find(PuqiaoBoatMover.HeadMarkerName);
            var stern = boat.Find(PuqiaoBoatMover.SternMarkerName);
            if (head == null || stern == null) return Vector3.forward;

            Vector3 d = boat.InverseTransformVector(head.position - stern.position);
            d.y = 0f;
            return d.sqrMagnitude < 1e-6f ? Vector3.forward : d.normalized;
        }

        static BoatChoreographyBuilder.StateFile Load(string fileName)
        {
            string path = Path.Combine(DataDir, fileName);
            if (!File.Exists(path))
            {
                Debug.LogError("[BoatBaker] 找不到 " + path);
                return null;
            }
            return JsonUtility.FromJson<BoatChoreographyBuilder.StateFile>(File.ReadAllText(path));
        }

        static string RowKey(string root, BoatChoreographyBuilder.Boat b)
            => root + "|" + b.name + "|" + Mathf.Max(1, b.dupIndex);

        // ---------------- 排序 ----------------

        static void SortByOrder(List<Item> list, string[] order)
        {
            var ordered = new List<Item>(list.Count);
            var used = new HashSet<Item>();

            if (order != null)
            {
                var seen = new Dictionary<string, int>();
                foreach (var raw in order)
                {
                    string name = raw.Trim();
                    seen.TryGetValue(name, out int k);
                    k++;
                    seen[name] = k;

                    foreach (var it in list)
                    {
                        if (used.Contains(it)) continue;
                        if (it.name != name) continue;
                        if (it.dup != k) continue;
                        ordered.Add(it);
                        used.Add(it);
                        break;
                    }
                }
            }

            var rest = new List<Item>();
            foreach (var it in list) if (!used.Contains(it)) rest.Add(it);
            rest.Sort((a, b) => a.S.z.CompareTo(b.S.z));
            ordered.AddRange(rest);

            list.Clear();
            list.AddRange(ordered);
        }
    }
}
