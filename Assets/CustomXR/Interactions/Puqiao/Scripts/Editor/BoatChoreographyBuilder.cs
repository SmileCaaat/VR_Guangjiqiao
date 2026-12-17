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
    /// 离线生成浮桥开合的船只编排（BoatMovePlan.json）。
    ///
    /// 输入：BoatLayout_Closed.json（并拢态）+ BoatLayout_Open.json（散开态，作为终点）
    /// 输出：每条船的起点 / 终点 / 两轴顺序 / 圆弧半径 / 起步延迟 / 时长，
    ///       并尽量保证任意时刻两条船不会比以前更挤（有冲突的往后顺延一个错峰）。
    ///
    /// 航线为什么固定「先 X 后 Z」：
    /// 岸边泊船是沿桥向（Z）一字排开的，终点是「沿同一排拉长、同时往外让一截」。
    /// 如果先走 Z，船要在排里横穿好几条邻船，就是之前看到的乱穿模；
    /// 先横向撑出去到自己最终的那一列，再顺着这一列滑到泊位，全程基本不会横切别人的航线，
    /// 也从侧面看像船夫先撑离岸边、再顺水滑一段。
    /// </summary>
    public static class BoatChoreographyBuilder
    {
        const string DataDir = "Assets/CustomXR/Interactions/Puqiao/Data";
        const string ClosedFile = "BoatLayout_Closed.json";
        const string OpenFile = "BoatLayout_Open.json";
        const string PlanFile = "BoatMovePlan.json";

        // 相邻两船的起步间隔（秒）。原来是「所有船同时错峰出发」，40 多条一起挤在船列里互相别着，
        // 只能靠运行时避碰硬挤。现在改成**组内一条一条离位**：前一条撑出去这段距离之后，
        // 后一条才开始掉头，队列清楚，也不会两条船抢同一个转身位。
        const float Stagger = 0.9f;
        const float DepartGap = 2.4f;      // 前一条开始航行后多久，后一条开始原地掉头
        const float PhaseGap = 1.6f;       // 两侧走完到中间浮船起步的间隔
        const float Speed = 4.2f;          // 参考航速（m/s）：内河撑船，慢一点才像船
        const float MinDuration = 2.0f;
        const float MaxDuration = 9.0f;
        const float ArcMax = 2.4f;         // 圆弧半径上限
        const float Penetration = 0.25f;   // 只有真穿进去超过这么多才顺延（只是靠近不算冲突）
        // 顺延解决不了「两条船的航线在空间上交叉」这种问题（实测推 0 次和 536 次剩下的冲突对完全一样），
        // 所以这里不再顺延，免得把总时长堆到 30 秒还什么问题都没解决。
        const int MaxPush = 0;
        const float ClearanceLead = 1.4f;  // 外侧船先让开多少秒，里侧的才起步
        const int Seed = 20261201;

        // ---------------- 玩家指定的离位顺序 ----------------
        // 写法和 BoatLayout 里的船名一致；同名船（YUCHUAN1 有两条 Boat_03 (5)）按**出现次序**
        // 依次对应 dupIndex 1 / 2 —— 这是唯一能区分它们的方式，光按名字查会抓到同一条。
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

        // ---------------- 状态文件结构（与 BoatPoseRecorder 输出对应） ----------------

        [Serializable] public class StateFile
        {
            public string recordedAt;
            public string scene;
            public Group[] groups;
            public int total;
        }

        [Serializable] public class Group
        {
            public string root;
            public float[] rootWp;
            public float[] rootWe;
            public float lossyScale;
            public int count;
            public Boat[] boats;
        }

        [Serializable] public class Boat
        {
            public int sibling;
            public string name;
            public int dupIndex;
            public bool active;
            public float[] wp;
            public float[] we;
            public float yaw;
            public float[] lp;
            public float[] le;
            public float[] ls;
            public float halfRight;
            public float halfFwd;
            public float topY;
        }

        /// <summary>船体在自身坐标系下的占地：半宽 / 半长，以及包围盒中心相对轴心的偏移。</summary>
        struct Foot
        {
            public float hr, hf, or, of;
        }

        /// <summary>排程用的内部条目。</summary>
        class Item
        {
            public PuqiaoBoatChoreography.Step step;
            public Foot foot;
            public float startTime;      // 绝对
            public float cx, cz, cr;     // 轨迹包围圆，粗筛用
            public float turnTime;       // 原地掉头
            public float sailTime;       // 航行
            public float parkTime;       // 到位摆正
            public float departYaw;      // 出发航向（开桥方向）
            public float arriveYaw;      // 到位航向（开桥方向）
        }

        /// <summary>
        /// v2 复刻开关：只给 <see cref="BuildV2"/> 用，跑完就复位。
        ///
        /// v2（2026-12-01 19:50 的首版编排）和 v5 的区别就四条：
        /// 轴序随机（不是固定先 X）、3.2 m/s（v5 是 4.2）、单船 1.8~4.5 s、步距 0.2 s；
        /// 并且**没有掉头/摆正**，船保持朝向沿弧线平移过去 —— 运行时把 `useNavAgent` 关掉就是这段行为。
        /// </summary>
        static bool v2Mode;

        static float CfgSpeed => v2Mode ? 1.8f : Speed;
        static float CfgMinDuration => v2Mode ? 3.0f : MinDuration;
        static float CfgMaxDuration => v2Mode ? 9.0f : MaxDuration;
        static float CfgStagger => v2Mode ? 0.35f : Stagger;

        [MenuItem("Tools/CustomXR/浮桥/船只/生成开合编排（v2 弧线平移 · 随机轴序）")]
        public static void BuildV2()
        {
            v2Mode = true;
            try { Build(); }
            finally { v2Mode = false; }
        }

        [MenuItem("Tools/CustomXR/浮桥/船只/生成开合编排（弧线转弯）")]
        public static void Build()
        {
            var closed = LoadState(ClosedFile);
            var open = LoadState(OpenFile);
            if (closed == null || open == null) return;

            var openMap = new Dictionary<string, Boat>();
            foreach (var g in open.groups)
            {
                if (g.boats == null) continue;
                foreach (var b in g.boats) openMap[Key(g.root, b)] = b;
            }

            UnityEngine.Random.InitState(Seed);

            // ---- 1. 收集 ----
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
                    Boat o;
                    if (!openMap.TryGetValue(Key(g.root, b), out o))
                    {
                        missing++;
                        continue;
                    }

                    var s = new PuqiaoBoatChoreography.Step
                    {
                        group = g.root,
                        name = b.name,
                        dupIndex = b.dupIndex,
                        sx = b.wp[0], sy = b.wp[1], sz = b.wp[2],
                        srx = b.we[0], sry = b.we[1], srz = b.we[2],
                        ex = o.wp[0], ey = o.wp[1], ez = o.wp[2],
                        erx = o.we[0], ery = o.we[1], erz = o.we[2],
                        // 轴序固定「先横向让开、再顺桥向滑」。
                        //
                        // v2 原本是随机先 X / 先 Z，但那是给**解析路径**用的：船按表插值，谁和谁交叉都无所谓。
                        // 换成 NavMesh 导航之后，agent 会自己绕路，随机轴序出来的 42 条航线交叉在一起，
                        // 互相别着谁也走不动（实测到位数卡在 13/42 不动）。所以这里必须是先 X 后 Z。
                        axisFirst = 0,
                    };

                    float legA = Mathf.Abs(s.ex - s.sx);
                    float legB = Mathf.Abs(s.ez - s.sz);
                    s.arc = Mathf.Max(0f, Mathf.Min(ArcMax, 0.4f * Mathf.Min(legA, legB)));

                    float len = PathLength(legA, legB, s.arc);
                    float sail = Mathf.Clamp(len / CfgSpeed, CfgMinDuration, CfgMaxDuration);

                    // 起步要先原地掉头、到位还要原地摆正。掉头**不占航行时间**（放在各自起航时刻之前，
                    // 见运行时的 since<0 分支），所以 duration 只含「航行 + 靠泊」；
                    // 掉头需要的提前量统一由全局 lead 补到时间轴最前面。
                    float dYaw = PuqiaoBoatChoreography.TangentYaw(s, 0f);
                    float aYaw = PuqiaoBoatChoreography.TangentYaw(s, 1f);
                    float turn = Mathf.Abs(Mathf.DeltaAngle(s.sry, dYaw)) / PuqiaoBoatMover.DefaultTurnSpeedDeg;
                    float park = Mathf.Abs(Mathf.DeltaAngle(aYaw, s.ery)) / PuqiaoBoatMover.DefaultTurnSpeedDeg;

                    // v2 没有掉头/摆正这两拍，时长就是航行本身，朝向按路径从头插到尾。
                    s.duration = v2Mode ? sail : sail + park;

                    Foot f;
                    var live = FindBoat(g.root, b.name, b.dupIndex);
                    if (live == null || !TryFootprint(live, out f))
                        f = new Foot { hr = b.halfRight * 0.7f, hf = b.halfFwd * 0.7f };

                    bucket.Add(new Item
                    {
                        step = s,
                        foot = f,
                        turnTime = turn,
                        sailTime = sail,
                        parkTime = park,
                        departYaw = dYaw,
                        arriveYaw = aYaw,
                    });
                }
            }

            // 出发顺序：**玩家指定的离位顺序**。YUCHUAN1 / YUCHUAN2 两组同时进行，组内严格依次 ——
            // 前一条撑离原位之后，后一条才开始掉头。中间浮船没指定，按「顺流排队」默认序。
            SortByOrder(side1, OrderYuchuan1);
            SortByOrder(side2, OrderYuchuan2);
            SortByOrder(mid, null);

            var phase1 = new List<Item>();
            for (int i = 0; i < Mathf.Max(side1.Count, side2.Count); i++)
            {
                if (i < side1.Count) phase1.Add(side1[i]);
                if (i < side2.Count) phase1.Add(side2[i]);
            }

            var phases = new List<List<Item>>();
            if (phase1.Count > 0) phases.Add(phase1);
            if (mid.Count > 0) phases.Add(mid);

            // ---- 2. 排程：组内一条一条来 ----
            // startTime 的语义是「开始航行」的时刻（掉头窗口在它之前 tt 秒）。
            // 下一条的 startTime = 上一条的 startTime + 上一条的掉头时长 + DepartGap，
            // 也就是「前一条已经撑出去 DepartGap 秒（约 10 米）、离开原位了」，后一条才起步。
            var placed = new List<Item>();
            placed.AddRange(side1);
            placed.AddRange(side2);
            placed.AddRange(mid);
            foreach (var it in placed) ComputeCircle(it);

            // 每条船都要在 t=0 之前完成掉头，所以时间轴整体后移一个「最长掉头时长」。
            // v2 没有掉头，时间轴直接从 0 开始。
            float lead = 0f;
            if (!v2Mode)
            {
                foreach (var it in placed) lead = Mathf.Max(lead, it.turnTime);
                lead += 0.2f;
            }

            ScheduleSerial(side1, lead);
            ScheduleSerial(side2, lead);

            float midStart = Mathf.Max(EndOf(side1), EndOf(side2)) + (v2Mode ? 0f : PhaseGap);
            ScheduleSerial(mid, midStart);

            int pushed = 0, unresolved = 0;

            // ---- 3. 组装 ----
            var plan = new PuqiaoBoatChoreography.Plan
            {
                version = v2Mode ? 2 : 5,
                builtAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                stagger = CfgStagger,
                phases = new PuqiaoBoatChoreography.Phase[phases.Count],
            };

            string[] labels = { "第一幕 · YUCHUAN1/2 按序逐条离位", "第二幕 · FUQIAO 浮船让开" };
            float total = 0f;
            for (int pi = 0; pi < phases.Count; pi++)
            {
                var list = phases[pi];
                float start = float.MaxValue;
                foreach (var it in list) start = Mathf.Min(start, it.startTime);
                if (list.Count == 0) start = 0f;

                var steps = new PuqiaoBoatChoreography.Step[list.Count];
                for (int i = 0; i < list.Count; i++)
                {
                    var it = list[i];
                    it.step.delay = it.startTime - start;
                    steps[i] = it.step;
                    total = Mathf.Max(total, it.startTime + it.step.duration);
                }

                plan.phases[pi] = new PuqiaoBoatChoreography.Phase
                {
                    label = labels[Mathf.Min(pi, labels.Length - 1)],
                    startTime = start,
                    boats = steps,
                };
            }
            plan.totalDuration = total;

            // 时间轴已经排好了（含全局 lead），这里不能再做「归一化重排」，
            // 否则会把两幕之间的间隔和提前量一起抹掉。

            // ---- 4. 落盘 ----
            string absDir = Application.dataPath + "/CustomXR/Interactions/Puqiao/Data";
            Directory.CreateDirectory(absDir);
            File.WriteAllText(Path.Combine(absDir, PlanFile), JsonUtility.ToJson(plan, true), new UTF8Encoding(false));
            AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);

            // ---- 5. 自检 ----
            var report = new StringBuilder();
            report.AppendLine("[BoatChoreography] " + placed.Count + " 条船，总时长 " + total.ToString("F1") + " 秒");
            for (int pi = 0; pi < plan.phases.Length; pi++)
            {
                var ph = plan.phases[pi];
                report.AppendLine("  " + ph.label + "：" + ph.boats.Length + " 条，从 " + ph.startTime.ToString("F1") + "s 起");
            }
            if (missing > 0) report.AppendLine("  散开态缺 " + missing + " 条（已跳过）");
            if (pushed > 0)
                report.AppendLine("  为避让顺延 " + pushed + " 次（累计 +" + (pushed * Stagger).ToString("F1") + " 秒）"
                                  + (unresolved > 0 ? "，其中 " + unresolved + " 条已到上限" : ""));

            report.AppendLine("  离位顺序（开桥 / 合桥取反）：");
            for (int i = 0; i < Mathf.Max(side1.Count, side2.Count); i++)
            {
                string l = i < side1.Count
                    ? side1[i].step.name.PadRight(14) + "@" + side1[i].startTime.ToString("F1") + "s"
                    : "";
                string r = i < side2.Count
                    ? side2[i].step.name.PadRight(14) + "@" + side2[i].startTime.ToString("F1") + "s"
                    : "";
                report.AppendLine("    " + (i + 1).ToString("00") + "  Y1 " + l.PadRight(26) + " | Y2 " + r);
            }
            if (mid.Count > 0)
                report.AppendLine("    FUQIAO " + mid.Count + " 条从 " + mid[0].startTime.ToString("F1") + "s 起");

            string st = CheckStatic(closed, "并拢态");
            if (st != null) report.AppendLine("  ⚠ " + st);
            string en = CheckStatic(open, "散开态");
            if (en != null) report.AppendLine("  ⚠ " + en);

            var bad = new List<(float gap, float t, Item a, Item b, float baseGap)>();
            for (int i = 0; i < placed.Count; i++)
                for (int j = i + 1; j < placed.Count; j++)
                {
                    if (Dist2(placed[i].cx, placed[i].cz, placed[j].cx, placed[j].cz) > placed[i].cr + placed[j].cr + 2f)
                        continue;

                    float baseGap = Mathf.Max(GapAt(placed[i], placed[j], false), GapAt(placed[i], placed[j], true));
                    if (baseGap < -0.5f) continue;    // 本来就在同一泊位里叠着

                    float allowed = Mathf.Min(-Penetration, baseGap - 0.10f);
                    float gap, when;
                    MinGapOverTime(placed[i], placed[j], out gap, out when);
                    if (gap < allowed - 0.01f) bad.Add((gap, when, placed[i], placed[j], baseGap));
                }

            bad.Sort((x, y) => x.gap.CompareTo(y.gap));
            report.AppendLine(bad.Count == 0
                ? "  全程未比起点/终点更挤 ✓"
                : "  ⚠ " + bad.Count + " 对船的轨迹比首末态更挤，最严重 6 对：");
            for (int i = 0; i < Mathf.Min(6, bad.Count); i++)
            {
                var x = bad[i];
                report.AppendLine("     " + x.gap.ToString("F2") + "m @ " + x.t.ToString("F1") + "s   "
                                  + x.a.step.group.Replace("Guangjiqiao/", "") + "/" + x.a.step.name + " ↔ "
                                  + x.b.step.group.Replace("Guangjiqiao/", "") + "/" + x.b.step.name
                                  + "（首末态 " + x.baseGap.ToString("F2") + "）");
            }
            report.AppendLine("  -> " + DataDir + "/" + PlanFile);

            Debug.Log(report.ToString());
            Selection.activeObject = AssetDatabase.LoadAssetAtPath<TextAsset>(DataDir + "/" + PlanFile);
        }

        /// <summary>
        /// 按玩家给的名单重排。名单里同一个名字出现两次时，依次对应 dupIndex 1、2
        /// （YUCHUAN1 就有两条都叫 <c>Boat_03 (5)</c>，按名字查会永远抓到同一条）。
        /// <paramref name="order"/> 为 null 或没覆盖到的船，按 <see cref="DepartureOrder"/> 补在最后。
        /// </summary>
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
                        if (it.step.name != name) continue;
                        if (Mathf.Max(1, it.step.dupIndex) != k) continue;
                        ordered.Add(it);
                        used.Add(it);
                        break;
                    }
                }
            }

            var rest = new List<Item>();
            foreach (var it in list)
                if (!used.Contains(it)) rest.Add(it);
            rest.Sort(DepartureOrder);
            ordered.AddRange(rest);

            list.Clear();
            list.AddRange(ordered);
        }

        /// <summary>
        /// 组内串行流水排程：<c>startTime</c> 是「开始航行」的时刻（掉头在它之前 tt 秒）。
        /// 下一条 = 上一条 + <see cref="Stagger"/>，即 v5 的 0.9 s 步距 —— 前一条刚撑出去
        /// 三四米、船身侧过来一点，后一条就接上掉头，整排像船夫一条条解缆。
        /// 掉头不占航行时间，所需的提前量由全局 <c>lead</c> 一次性补到时间轴最前面。
        ///
        /// 别改回 `turnTime + DepartGap`：那样 13 条船要排 80 秒，整幕拖到 146 s，
        /// 语音早就讲完了船还在原地晒太阳。
        /// </summary>
        static void ScheduleSerial(List<Item> list, float from)
        {
            float cursor = from;
            foreach (var it in list)
            {
                it.startTime = cursor;
                cursor += CfgStagger;
            }
        }

        static float EndOf(List<Item> list)
        {
            float end = 0f;
            foreach (var it in list) end = Mathf.Max(end, it.startTime + it.step.duration);
            return end;
        }

        /// <summary>出发顺序（名单没覆盖到的船用）：
        /// 按「往哪头走」排队 —— 先往 -Z 最远的、再基本不动的、最后往 +Z 最远的。</summary>
        static int DepartureOrder(Item a, Item b)
        {
            int ra = DirRank(a), rb = DirRank(b);
            if (ra != rb) return ra.CompareTo(rb);
            if (ra == 2) return b.step.ez.CompareTo(a.step.ez);   // 往 +Z：目标越大越先
            if (ra == 0) return a.step.ez.CompareTo(b.step.ez);   // 往 -Z：目标越小越先
            return a.step.sz.CompareTo(b.step.sz);
        }

        static int DirRank(Item it)
        {
            float dz = it.step.ez - it.step.sz;
            if (dz > 0.5f) return 2;
            if (dz < -0.5f) return 0;
            return 1;
        }

        // ---------------- 船体尺寸 ----------------

        static string Key(string root, Boat b)
        {
            return root + "|" + b.name + "|" + Mathf.Max(1, b.dupIndex);
        }

        static StateFile LoadState(string fileName)
        {
            string path = DataDir + "/" + fileName;
            var ta = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
            if (ta == null)
            {
                Debug.LogError("[BoatChoreography] 读不到 " + path);
                return null;
            }
            return JsonUtility.FromJson<StateFile>(ta.text);
        }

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

        /// <summary>
        /// 用网格包围盒在**船体自身轴**上量尺寸：网格角点先转成世界坐标，再投影到船的 right / forward。
        /// 这样尺寸与船的朝向无关；同时算出包围盒中心相对轴心的偏移（很多船的轴心在船头）。
        /// </summary>
        static bool TryFootprint(Transform boat, out Foot foot)
        {
            foot = new Foot();
            Vector3 p0 = boat.position, right = boat.right, fwd = boat.forward;
            float minR = float.MaxValue, maxR = float.MinValue;
            float minF = float.MaxValue, maxF = float.MinValue;
            bool any = false;

            foreach (var r in boat.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || !r.enabled) continue;
                if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;

                Bounds mb = r.localBounds;
                if (mb.size.sqrMagnitude < 1e-8f) continue;

                Vector3 c = mb.center, e = mb.extents;
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 wp = r.transform.TransformPoint(c + new Vector3(sx * e.x, sy * e.y, sz * e.z));
                    Vector3 d = wp - p0;
                    float a = Vector3.Dot(d, right);
                    float b = Vector3.Dot(d, fwd);
                    if (a < minR) minR = a;
                    if (a > maxR) maxR = a;
                    if (b < minF) minF = b;
                    if (b > maxF) maxF = b;
                    any = true;
                }
            }

            if (!any) return false;

            foot.hr = (maxR - minR) * 0.5f;
            foot.hf = (maxF - minF) * 0.5f;
            foot.or = (maxR + minR) * 0.5f;
            foot.of = (maxF + minF) * 0.5f;
            return foot.hr > 0.2f && foot.hf > 0.2f;
        }

        static float PathLength(float legA, float legB, float arc)
        {
            if (arc <= 0.01f) return legA + legB;
            return (legA - arc) + arc * Mathf.PI * 0.5f + (legB - arc);
        }

        static float Dist2(float x1, float z1, float x2, float z2)
        {
            float dx = x1 - x2, dz = z1 - z2;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        // ---------------- 几何 ----------------

        static Vector2 Fwd(float yaw)
        {
            float r = yaw * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(r), Mathf.Cos(r));
        }

        static Vector2 Right(float yaw)
        {
            float r = yaw * Mathf.Deg2Rad;
            return new Vector2(Mathf.Cos(r), -Mathf.Sin(r));
        }

        /// <summary>把船体占地按位姿展开成世界坐标下的 OBB 中心。</summary>
        static Vector2 CenterOf(Vector3 pos, float yaw, Foot f)
        {
            Vector2 r = Right(yaw), w = Fwd(yaw);
            return new Vector2(pos.x, pos.z) + r * f.or + w * f.of;
        }

        /// <summary>
        /// 两个 OBB 的**有向间距**：&gt;0 表示分开多少米，&lt;0 表示穿进去多少米。
        /// 分离轴判定要取四条轴里「最松」的那一条（只要有一条轴投影不重叠就算分开），
        /// 取最小会把并排停靠的两条船算成互相穿进去好几米。
        /// </summary>
        static float GapOBB(Vector2 ca, float ayaw, Foot fa, Vector2 cb, float byaw, Foot fb)
        {
            Vector2 ra = Right(ayaw), wa = Fwd(ayaw);
            Vector2 rb = Right(byaw), wb = Fwd(byaw);
            Vector2 d = cb - ca;
            Vector2[] axes = { ra, wa, rb, wb };

            float max = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector2 axis = axes[i];
                float ea = Mathf.Abs(Vector2.Dot(ra, axis)) * fa.hr + Mathf.Abs(Vector2.Dot(wa, axis)) * fa.hf;
                float eb = Mathf.Abs(Vector2.Dot(rb, axis)) * fb.hr + Mathf.Abs(Vector2.Dot(wb, axis)) * fb.hf;
                float gap = Mathf.Abs(Vector2.Dot(d, axis)) - (ea + eb);
                if (gap > max) max = gap;
            }
            return max;
        }

        // ---------------- 排程 / 检测 ----------------

        static void ComputeCircle(Item it)
        {
            var s = it.step;
            float cx = (s.sx + s.ex) * 0.5f;
            float cz = (s.sz + s.ez) * 0.5f;
            float r = 0f;
            r = Mathf.Max(r, Dist2(s.sx, s.sz, cx, cz));
            r = Mathf.Max(r, Dist2(s.ex, s.ez, cx, cz));
            r = Mathf.Max(r, Dist2(s.axisFirst == 0 ? s.ex : s.sx, s.axisFirst == 0 ? s.sz : s.ez, cx, cz));
            r += Mathf.Sqrt(it.foot.hr * it.foot.hr + it.foot.hf * it.foot.hf);
            it.cx = cx;
            it.cz = cz;
            it.cr = r;
        }

        static float Progress(Item it, float t)
        {
            return it.step.duration > 0.001f ? Mathf.Clamp01((t - it.startTime) / it.step.duration) : 1f;
        }

        /// <summary>
        /// 某一时刻的位姿（排程自检用）。
        ///
        /// 只对**航行段**做扫掠检测：原地掉头 / 到位摆正都是「在泊位里转一圈」，
        /// 船头必然扫过邻船（并拢态船距只有 1~3 m），这不是排程能解决的 ——
        /// 把它算进来只会把每条船都往后推，把总时长推到 20 秒以上，反而更乱。
        /// 所以这两拍按「停在原地、保持设计朝向」处理，和旧版一致。
        /// </summary>
        static void PoseAt(Item it, float t, out Vector3 pos, out float yaw)
        {
            var s = it.step;
            Vector3 S = new Vector3(s.sx, s.sy, s.sz);
            Vector3 E = new Vector3(s.ex, s.ey, s.ez);
            float since = t - it.startTime;

            if (since <= 0f) { pos = S; yaw = s.sry; return; }

            if (since < it.turnTime) { pos = S; yaw = s.sry; return; }

            if (since < it.turnTime + it.sailTime)
            {
                float u = (since - it.turnTime) / Mathf.Max(0.01f, it.sailTime);
                Vector3 euler;
                PuqiaoBoatChoreography.EvalPath(s, PuqiaoBoatChoreography.Smooth(Mathf.Clamp01(u)), out pos, out euler);
                yaw = euler.y;
                return;
            }

            pos = E;
            yaw = s.ery;
        }

        static float GapAt(Item a, Item b, bool atEnd)
        {
            var sa = a.step;
            var sb = b.step;
            if (atEnd)
                return GapOBB(CenterOf(new Vector3(sa.ex, sa.ey, sa.ez), sa.ery, a.foot), sa.ery, a.foot,
                              CenterOf(new Vector3(sb.ex, sb.ey, sb.ez), sb.ery, b.foot), sb.ery, b.foot);
            return GapOBB(CenterOf(new Vector3(sa.sx, sa.sy, sa.sz), sa.sry, a.foot), sa.sry, a.foot,
                          CenterOf(new Vector3(sb.sx, sb.sy, sb.sz), sb.sry, b.foot), sb.sry, b.foot);
        }

        static float MinGapOverTime(Item a, Item b, out float gap, out float when)
        {
            float from = Mathf.Min(a.startTime, b.startTime);
            float to = Mathf.Max(a.startTime + a.step.duration, b.startTime + b.step.duration);
            const float dt = 0.06f;

            float min = float.MaxValue;
            float at = from;
            Vector3 pa, pb;
            float ya, yb;
            for (float t = from; t <= to + dt; t += dt)
            {
                PoseAt(a, t, out pa, out ya);
                PoseAt(b, t, out pb, out yb);
                float d = GapOBB(CenterOf(pa, ya, a.foot), ya, a.foot,
                                 CenterOf(pb, yb, b.foot), yb, b.foot);
                if (d < min) { min = d; at = t; }
            }

            gap = min;
            when = at;
            return min;
        }

        static Item FirstConflict(Item it, List<Item> placed)
        {
            foreach (var o in placed)
            {
                if (Dist2(it.cx, it.cz, o.cx, o.cz) > it.cr + o.cr + 2f) continue;

                float baseGap = Mathf.Max(GapAt(it, o, false), GapAt(it, o, true));
                if (baseGap < -0.5f) continue;    // 本来就叠在同一个泊位里，怎么排都分开不了

                // 判据：本来分开的两条船，全程不许贴到一起；本来就叠着的，
                // 只要求别比首末态更严重。用"绝对穿入深度"做阈值，
                // 才不会因为中途轻微收拢就无休止地顺延。
                float allowed = Mathf.Min(-Penetration, baseGap - 0.10f);

                float gap, when;
                MinGapOverTime(it, o, out gap, out when);
                if (gap < allowed) return o;
            }
            return null;
        }

        static string CheckStatic(StateFile file, string label)
        {
            var boats = new List<Boat>();
            var roots = new List<string>();
            foreach (var g in file.groups)
            {
                if (g.boats == null) continue;
                foreach (var b in g.boats)
                {
                    boats.Add(b);
                    roots.Add(g.root);
                }
            }

            int hits = 0;
            float worst = 0f;
            string first = null;
            for (int i = 0; i < boats.Count; i++)
                for (int j = i + 1; j < boats.Count; j++)
                {
                    var a = boats[i];
                    var b = boats[j];
                    Foot fa = FootOf(roots[i], a), fb = FootOf(roots[j], b);
                    float gap = GapOBB(CenterOf(new Vector3(a.wp[0], a.wp[1], a.wp[2]), a.we[1], fa), a.we[1], fa,
                                       CenterOf(new Vector3(b.wp[0], b.wp[1], b.wp[2]), b.we[1], fb), b.we[1], fb);
                    if (gap >= -0.35f) continue;
                    hits++;
                    if (gap < worst || first == null)
                    {
                        worst = gap;
                        first = a.name + " / " + b.name + " 穿入 " + (-gap).ToString("F2") + " m";
                    }
                }

            if (hits == 0) return null;
            return label + "有 " + hits + " 对船明显穿模，最严重：" + first;
        }

        static Foot FootOf(string root, Boat b)
        {
            var t = FindBoat(root, b.name, b.dupIndex);
            Foot f;
            if (t != null && TryFootprint(t, out f)) return f;
            f.hr = b.halfRight * 0.7f;
            f.hf = b.halfFwd * 0.7f;
            f.or = 0f;
            f.of = 0f;
            return f;
        }
    }
}
