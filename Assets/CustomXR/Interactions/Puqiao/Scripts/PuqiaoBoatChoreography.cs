using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 浮桥「开合」船只编排：把 YUCHUAN1 / YUCHUAN2 / FUCHUAN 三组船按预定路线挪动。
    ///
    /// 路线规律（数据由 <c>BoatChoreographyBuilder</c> 离线算好写进 JSON，运行时只负责播）：
    /// - 每条船先横向让开（X），再沿桥向滑到自己的泊位（Z），两段之间用四分之一圆弧倒角，
    ///   看起来是「撑出去、顺着岸边滑一段、靠回来」，而不是横穿别人的泊位；
    /// - 同组船每 0.2 秒依次起步，像一道波从桥头推向桥尾；
    /// - 开桥分两幕：先左右两侧的 YUCHUAN1 / YUCHUAN2，再中间的 FUQIAO 浮船。
    ///
    /// 合桥不是「把开桥倒着按原顺序再放一遍」，而是**整条时间轴镜像**：
    /// 最后离位的（中间的浮船）最先归位，两侧的船最后归位——这样中间的通道先补上，
    /// 而且镜像后的轨迹与开桥完全同一条几何路径，不会因为顺序变了又撞一次。
    /// </summary>
    [DisallowMultipleComponent]
    public class PuqiaoBoatChoreography : MonoBehaviour
    {
        [Header("数据")]
        [Tooltip("BoatMovePlan.json（由 Tools/CustomXR/浮桥/船只/生成开合编排 生成）")]
        [SerializeField] TextAsset planAsset;

        [Header("播放")]
        [Tooltip("进入场景时先把船摆到「并拢态」，播开桥时再散开")]
        [SerializeField] bool applyClosedOnAwake = true;
        [Tooltip("整体速度倍率，>1 更快（编辑器里微调节奏用，不用重跑生成器）")]
        [SerializeField] float speedScale = 1f;

        [Header("导航（NavMeshAgent）")]
        [Tooltip("用 NavMesh 导航代替解析路径：船头（Boathead）朝运动方向开")]
        [SerializeField] bool useNavAgent = true;
        [Tooltip("速度余量，>1 让船稍早到，避免被时间轴追着瞬移")]
        [SerializeField] float navSpeedSlack = 1.05f;
        [Tooltip("最高航速（m/s）。宁可晚到也不要开成快艇")]
        [SerializeField] float maxSailSpeed = 5.5f;
        [Tooltip("水面 NavMesh 覆盖范围（世界 XZ 中心与尺寸），要盖住所有船的航行范围")]
        [SerializeField] Vector2 navAreaCenter = new Vector2(-10f, 5f);
        [SerializeField] Vector2 navAreaSize = new Vector2(300f, 300f);

        [Header("掉头 / 靠泊")]
        [Tooltip("原地掉头的角速度（度/秒）。只有转到位才开始走，所以船不会边漂边扭头")]
        [SerializeField] float turnInPlaceSpeed = PuqiaoBoatMover.DefaultTurnSpeedDeg;
        [Tooltip("对准容差（度）：船头与出发航向夹角小于它就算掉好头了")]
        [SerializeField] float alignTolerance = 6f;
        [Tooltip("撑篙离岸的速度（m/s）：原地转不开时先平着撑出去找空间，慢一点才像人撑的")]
        [SerializeField] float crabSpeed = 2.4f;
        [Tooltip("计划时间跑完之后，最多再等多久让被挡的船停稳（秒）")]
        [SerializeField] float settleGrace = 25f;

        [Header("调试")]
        [SerializeField] bool logTimeline;
        [Tooltip("每帧统计所有船两两的间距（O(n²)，只用于验收，平时关掉）")]
        [SerializeField] bool measureGaps;

        /// <summary>本轮开合期间两船之间的最小间距（米，负数是穿进去多少）。</summary>
        public float DebugWorstGap { get; private set; } = 999f;
        /// <summary>最小间距出现在哪两条船之间。</summary>
        public string DebugWorstPair { get; private set; } = "";
        /// <summary>
        /// 最严重的一次「越线」多少米 = 该船对的合法下限 − 实际间距。&gt;0 就一定犯规了。
        /// 这是真正该看的数：并拢态本来就几十对船叠着，光看绝对间距分不清是玩家摆的还是动画压的。
        /// 没越线时是负数，-999 表示还没测过。
        /// </summary>
        public float DebugWorstExcess { get; private set; } = -999f;
        /// <summary>越线最严重的那一对。</summary>
        public string DebugWorstExcessPair { get; private set; } = "";
        /// <summary>比出发时还挤（恶化超过 5cm）的船对数量。</summary>
        public int DebugWorsenedPairs { get; private set; }
        /// <summary>绝对穿模超过 30cm 的船对数量。</summary>
        public int DebugDeepPairs { get; private set; }

        [Serializable]
        public class Step
        {
            public string group;
            public string name;
            public int dupIndex;

            public float sx, sy, sz;
            public float srx, sry, srz;
            public float ex, ey, ez;
            public float erx, ery, erz;

            public int axisFirst;      // 0 = 先 X 后 Z，1 = 先 Z 后 X
            public float delay;        // 相对本幕开始
            public float duration;
            public float arc;          // 圆弧半径（0 = 直角拐）
        }

        [Serializable]
        public class Phase
        {
            public string label;
            public float startTime;
            public Step[] boats;
        }

        [Serializable]
        public class Plan
        {
            public int version;
            public string builtAt;
            public float stagger;
            public float totalDuration;
            public Phase[] phases;
        }

        Plan plan;

        readonly List<Transform> targets = new List<Transform>();
        readonly List<Step> steps = new List<Step>();
        readonly List<float> openStart = new List<float>();
        /// <summary>当前这一遍实际用的起步时刻（开桥=原表，合桥=镜像表）。</summary>
        readonly List<float> playStart = new List<float>();
        /// <summary>与 targets 同序的导航驱动；useNavAgent=false 时全为 null。</summary>
        readonly List<PuqiaoBoatMover> movers = new List<PuqiaoBoatMover>();

        /// <summary>开桥方向（u: 0→1）在起点 / 终点的切线朝向（度）。合桥就是它反向。</summary>
        readonly List<float> openDepartYaw = new List<float>();
        readonly List<float> openArriveYaw = new List<float>();
        /// <summary>每一步的三段时间预算（秒，未乘 rate）：原地掉头 / 航行 / 到位摆正。</summary>
        readonly List<float> turnTimePlan = new List<float>();
        readonly List<float> sailTimePlan = new List<float>();
        readonly List<float> parkTimePlan = new List<float>();

        /// <summary>浮桥是否处于散开（开桥）状态。</summary>
        public bool IsOpen { get; private set; }
        /// <summary>是否正在播动画。</summary>
        public bool IsPlaying { get; private set; }
        /// <summary>动画何时结束（用于和语音排队）。</summary>
        public float BusyUntil { get; private set; }
        /// <summary>整场时长（秒），数据没加载时为 0。</summary>
        public float TotalDuration
        {
            get
            {
                if (plan == null) Load();
                return plan != null ? plan.totalDuration / Mathf.Max(0.01f, speedScale) : 0f;
            }
        }

        /// <summary>
        /// 编排表里的原始总时长（**不受 `speedScale` 影响**）。
        /// 开场流程用它按「语音说到第几句」反算这一遍该跑多快。
        /// </summary>
        public float PlanDuration
        {
            get
            {
                if (plan == null) Load();
                return plan != null ? plan.totalDuration : 0f;
            }
        }

        void Awake()
        {
            Load();
            if (useNavAgent) EnsureNav();
            if (applyClosedOnAwake) SetInstant(false);
        }

        /// <summary>
        /// 建水面 NavMesh + 给每条船挂上 <see cref="PuqiaoBoatMover"/>。
        /// 船本身不需要在编辑器里预先挂组件，运行时补齐，重跑生成器换了船也不会漏。
        /// </summary>
        void EnsureNav()
        {
            if (!PuqiaoWaterNavMesh.IsBuilt)
            {
                float y;
                if (!PuqiaoWaterNavMesh.TryFindWaterLevel(out y))
                {
                    y = -1.29f;
                    Debug.LogWarning("[BoatChoreography] 没找到水面，按 y=-1.29 建导航网格", this);
                }
                PuqiaoWaterNavMesh.Build(y, navAreaCenter, navAreaSize);
            }

            movers.Clear();
            for (int i = 0; i < targets.Count; i++)
            {
                var tr = targets[i];
                PuqiaoBoatMover m = null;
                if (tr != null)
                {
                    m = tr.GetComponent<PuqiaoBoatMover>();
                    if (m == null) m = tr.gameObject.AddComponent<PuqiaoBoatMover>();
                }
                movers.Add(m);
            }
        }

        void Load()
        {
            if (plan == null && planAsset != null)
                plan = JsonUtility.FromJson<Plan>(planAsset.text);

            if (plan == null || plan.phases == null) return;

            targets.Clear();
            steps.Clear();
            openStart.Clear();
            playStart.Clear();
            openDepartYaw.Clear();
            openArriveYaw.Clear();
            turnTimePlan.Clear();
            sailTimePlan.Clear();
            parkTimePlan.Clear();

            foreach (var phase in plan.phases)
            {
                if (phase == null || phase.boats == null) continue;
                foreach (var s in phase.boats)
                {
                    if (s == null) continue;
                    var t = Resolve(s);
                    if (t == null)
                    {
                        Debug.LogWarning("[BoatChoreography] 找不到船：" + s.group + "/" + s.name, this);
                        continue;
                    }
                    targets.Add(t);
                    steps.Add(s);
                    openStart.Add(phase.startTime + s.delay);
                    playStart.Add(0f);

                    // 开桥方向的起止切线：掉头要朝它转，靠泊要从它转回设计朝向
                    float dYaw = TangentYaw(s, 0f);
                    float aYaw = TangentYaw(s, 1f);
                    openDepartYaw.Add(dYaw);
                    openArriveYaw.Add(aYaw);

                    float turnDeg = Mathf.Abs(Mathf.DeltaAngle(s.sry, dYaw));
                    float parkDeg = Mathf.Abs(Mathf.DeltaAngle(aYaw, s.ery));
                    float turn = turnDeg / Mathf.Max(1f, turnInPlaceSpeed);
                    float park = parkDeg / Mathf.Max(1f, turnInPlaceSpeed);

                    // 生成器写出来的 duration = 航行 + 靠泊（**不含原地掉头**，掉头在起航时刻之前）。
                    // 这里把航行段还原出来，用于「剩余距离 / 剩余时间」调速。
                    float sail = Mathf.Max(0.6f, s.duration - park);

                    turnTimePlan.Add(turn);
                    parkTimePlan.Add(park);
                    sailTimePlan.Add(sail);
                }
            }
        }

        /// <summary>路径在 u 处的切线朝向（度，水平面）。生成器算「掉头要多久」时也用这个。</summary>
        public static float TangentYaw(Step s, float u)
        {
            float a = Mathf.Clamp01(u - 0.004f);
            float b = Mathf.Clamp01(u + 0.004f);
            EvalPath(s, a, out Vector3 pa, out _);
            EvalPath(s, b, out Vector3 pb, out _);

            Vector3 d = pb - pa;
            d.y = 0f;
            if (d.sqrMagnitude < 1e-8f) return u < 0.5f ? s.sry : s.ery;
            return Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
        }

        /// <summary>按「分组路径 + 名字 + 第几个同名」定位船，重名船靠 dupIndex 区分。</summary>
        static Transform Resolve(Step s)
        {
            var root = GameObject.Find(s.group);
            if (root == null) return null;

            int seen = 0;
            foreach (Transform t in root.transform)
            {
                if (t.name != s.name) continue;
                seen++;
                if (seen == Mathf.Max(1, s.dupIndex)) return t;
            }
            return null;
        }

        // ---------------- 对外接口 ----------------

        /// <summary>
        /// 开桥：并拢 → 散开，结束后 IsOpen = true。
        /// <paramref name="rate"/> 大于 0 时用这个倍率播（< 0 则用 Inspector 上的 speedScale），
        /// 开场流程靠它把「船让开水道」的收尾时刻对到某句语音上。
        /// </summary>
        public IEnumerator OpenRoutine(float rate = -1f) => Play(true, rate);
        /// <summary>合桥：散开 → 并拢。先中间浮船，再两侧泊船。</summary>
        public IEnumerator CloseRoutine(float rate = -1f) => Play(false, rate);

        IEnumerator Play(bool open, float rateOverride = -1f)
        {
            Load();
            if (steps.Count == 0) yield break;

            // 已经处于目标状态就直接返回。否则重复调用（流程收尾又喊了一次合桥）会让整排船
            // 先瞬移到另一端、再从头演一遍——玩家看到的就是"归位了两次"。
            if (!IsPlaying && IsOpen == open) yield break;

            // 先把起点摆正，避免第一帧从别处瞬移过来
            if (IsOpen != open) SetInstant(!open);

            float rate = rateOverride > 0f ? rateOverride : Mathf.Max(0.01f, speedScale);
            float total = 0f;
            for (int i = 0; i < steps.Count; i++)
                total = Mathf.Max(total, openStart[i] + steps[i].duration);
            total /= rate;

            BuildSchedule(open, total, rate);

            IsPlaying = true;
            BusyUntil = Time.time + total;

            // 避碰基线：以「出发位姿」和「泊位姿」两端里更宽松的那个为准
            if (useNavAgent && movers.Count == steps.Count)
            {
                var endPos = new Vector3[movers.Count];
                var endRot = new Quaternion[movers.Count];

                for (int i = 0; i < movers.Count; i++)
                {
                    EvalPath(steps[i], open ? 1f : 0f, out Vector3 p, out Vector3 e);
                    endPos[i] = p;
                    endRot[i] = Quaternion.Euler(e);
                }

                PuqiaoBoatClearance.Begin(movers, endPos, endRot);
            }

            DebugWorstGap = 999f;
            DebugWorstPair = "";
            DebugWorstExcess = -999f;
            DebugWorstExcessPair = "";
            DebugWorsenedPairs = 0;
            DebugDeepPairs = 0;

            if (logTimeline)
                Debug.Log("[BoatChoreography] " + (open ? "开桥" : "合桥") + " 开始，预计 " + total.ToString("F2") + " 秒，共 " + steps.Count + " 条船", this);

            float t = 0f;
            while (t < total)
            {
                t += Time.deltaTime;
                Apply(t, open, rate);
                yield return null;
            }

            // 真实感优先：被别的船挡过的那些会晚到，这里等它们真的停稳再收工，
            // 最多再等 settleGrace 秒（再久就强制吸附，避免两条船互相干等卡死）。
            if (useNavAgent)
            {
                float deadline = Time.time + settleGrace;
                while (Time.time < deadline && !AllSettled(open))
                {
                    t += Time.deltaTime;
                    Apply(t, open, rate);
                    yield return null;
                }
            }

            Apply(t, open, rate);
            ForceSettle(open);

            if (useNavAgent) PuqiaoBoatClearance.End();

            IsOpen = open;
            IsPlaying = false;
        }

        /// <summary>所有船都到泊位、朝向也摆正了没。</summary>
        bool AllSettled(bool open)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                var m = (i < movers.Count) ? movers[i] : null;
                if (m == null) continue;

                var s = steps[i];
                Vector3 target = open
                    ? new Vector3(s.ex, s.ey, s.ez)
                    : new Vector3(s.sx, s.sy, s.sz);
                float parkYaw = open ? s.ery : s.sry;

                if ((m.CleanPosition - target).sqrMagnitude > 0.36f) return false;
                if (Mathf.Abs(Mathf.DeltaAngle(m.CleanYaw, parkYaw)) > 2f) return false;
            }
            return true;
        }

        /// <summary>收工：把还在半路的船直接摆到终点（只在等超时之后才用）。</summary>
        void ForceSettle(bool open)
        {
            if (!useNavAgent) return;

            for (int i = 0; i < steps.Count; i++)
            {
                var m = (i < movers.Count) ? movers[i] : null;
                if (m == null) continue;

                var s = steps[i];
                Vector3 target = open
                    ? new Vector3(s.ex, s.ey, s.ez)
                    : new Vector3(s.sx, s.sy, s.sz);

                if ((m.CleanPosition - target).sqrMagnitude > 0.36f)
                    m.SnapToYaw(target, open ? s.ery : s.sry);
                else
                    m.SetYaw(open ? s.ery : s.sry);
            }
        }

        /// <summary>
        /// 开桥按原表出发；合桥把整条时间轴镜像（t' = 总时长 − 原结束时刻），
        /// 于是最后完成的中间浮船最先动，两侧泊船最后动，而几何轨迹一字不改。
        /// </summary>
        void BuildSchedule(bool open, float total, float rate)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                float start = openStart[i] / rate;
                float dur = steps[i].duration / rate;
                playStart[i] = open ? start : Mathf.Max(0f, total - (start + dur));
            }
        }

        /// <summary>不播动画，直接摆到并拢 / 散开状态。</summary>
        public void SetInstant(bool open)
        {
            Load();
            if (useNavAgent && movers.Count != steps.Count) EnsureNav();

            for (int i = 0; i < steps.Count; i++)
            {
                var tr = targets[i];
                if (tr == null) continue;
                EvalPath(steps[i], open ? 1f : 0f, out Vector3 pos, out Vector3 euler);

                var m = (useNavAgent && i < movers.Count) ? movers[i] : null;
                if (m != null) m.SnapTo(pos, Quaternion.Euler(euler));
                else
                {
                    tr.position = pos;
                    tr.rotation = Quaternion.Euler(euler);
                }
            }
            IsOpen = open;
            IsPlaying = false;
        }

        // ---------------- 逐帧求值 ----------------

        void Apply(float t, bool open, float rate)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                var s = steps[i];
                var tr = targets[i];
                if (tr == null) continue;

                var m = (useNavAgent && i < movers.Count) ? movers[i] : null;
                if (m != null)
                {
                    ApplyNav(i, s, m, t - playStart[i], open, rate);
                    continue;
                }

                float dur = Mathf.Max(0.001f, s.duration / rate);
                float p = Mathf.Clamp01((t - playStart[i]) / dur);
                float u = open ? p : 1f - p;
                EvalPath(s, Smooth(u), out Vector3 pos, out Vector3 euler);
                tr.position = pos;
                tr.rotation = Quaternion.Euler(euler);
            }

            if (measureGaps) SampleGaps();
        }

        /// <summary>
        /// 验收用：统计当前这一帧两两船的距离，记下最差值和「比出发时更挤」的对数。
        /// 平时关掉（每帧 O(n²)）。
        /// </summary>
        void SampleGaps()
        {
            int n = movers.Count;
            int worsened = 0, deep = 0;

            for (int a = 0; a < n; a++)
            {
                var ma = movers[a];
                if (ma == null) continue;

                for (int b = a + 1; b < n; b++)
                {
                    var mb = movers[b];
                    if (mb == null) continue;

                    float g = PuqiaoBoatClearance.GapOf(ma, ma.CleanPosition, ma.CleanRotation,
                                                        mb, mb.CleanPosition, mb.CleanRotation);
                    if (g < DebugWorstGap)
                    {
                        DebugWorstGap = g;
                        DebugWorstPair = ma.name + " ↔ " + mb.name;
                    }

                    // 基线 = 两端里更挤的那个（合法下限）。低于它就是「比任何停稳状态都更挤」，
                    // 也就是这一帧真的压到别人了。
                    // 基线在 Clearance.End() 之后会被清掉（返回 999），那种帧不参与统计。
                    float line = ma.BaselineOf(mb);
                    if (line > 1f) continue;

                    if (g < line - 0.05f) worsened++;
                    if (g < Mathf.Min(line, 0f) - 0.3f) deep++;

                    float excess = line - g;               // 越大越糟；>0 就是越线
                    if (excess > DebugWorstExcess)
                    {
                        DebugWorstExcess = excess;
                        DebugWorstExcessPair = ma.name + " ↔ " + mb.name
                                               + "（间距 " + g.ToString("F2") + "，下限 " + line.ToString("F2") + "）";
                    }
                }
            }

            if (worsened > DebugWorsenedPairs) DebugWorsenedPairs = worsened;
            if (deep > DebugDeepPairs) DebugDeepPairs = deep;
        }

        /// <summary>
        /// 一步船的动作，分三段（时间预算由生成器写进 <c>duration</c>，这里按 rate 缩放）：
        ///
        /// 1. **原地掉头** —— 船头先转到出发航向，转到位之前一米都不动。
        ///    这是这次改的重点：原来是「边漂边慢慢扭头」，玩家看到的是横着平移、
        ///    快到泊位才把船头摆过来。现在掉头是独立的一拍，且由外向里依次进行。
        /// 2. **航行** —— 船头朝速度方向开，按剩余距离/剩余时间调速。
        /// 3. **到位摆正** —— 停稳之后再原地转回设计朝向（桥板要对位，朝向必须精确），
        ///    不会再出现「一边平移一边扭头」。
        /// </summary>
        void ApplyNav(int i, Step s, PuqiaoBoatMover m, float since, bool open, float rate)
        {
            float r = Mathf.Max(0.01f, rate);

            float tt = turnTimePlan[i] / r;
            float st = sailTimePlan[i] / r;

            Vector3 start = new Vector3(s.sx, s.sy, s.sz);
            Vector3 end = new Vector3(s.ex, s.ey, s.ez);
            Vector3 target = open ? end : start;
            Vector3 from = open ? start : end;

            float departYaw = open ? openDepartYaw[i] : openArriveYaw[i] + 180f;
            float parkYaw = open ? s.ery : s.sry;

            // ---- 还没到掉头的时候：老实待在出发地 ----
            // since 以「起航时刻」为 0，所以掉头窗口是 [-tt, 0)。这样做是为了不占用航行时间，
            // 每条船还是按原来的 0.2 秒节拍起航 —— 否则各自掉头快慢不同，出发顺序会被打乱，
            // 整条水道立刻挤成一团（实测冲突从 3 对涨到 27 对）。
            if (since < -tt)
            {
                if (m.IsNavigating) m.Halt();

                float fromYaw = open ? s.sry : s.ery;
                if ((m.CleanPosition - from).sqrMagnitude > 0.01f)
                    m.SnapToYaw(from, fromYaw);            // 位置错了才重摆，别每帧拧朝向
                return;
            }

            // ---- 1. 掉头：能原地转就原地转 ----
            // 最外圈的船旁边就是开阔水面，转得开，于是实打实是「先掉头、再移动」。
            // 里圈的船被左右邻船夹着（并拢态船距只有 1.3~2.8 m，转 90° 在几何上根本转不过去），
            // 所以补一个物理上成立的动作：像船夫撑篙一样**先平着撑出去**，一撑到有空间就立刻掉头，
            // 掉完头才加油走 —— 而不是原来那种「一路横着漂、快到泊位才扭头」。
            Vector3 departDir = DirFromYaw(departYaw);
            if (m.HeadingError(departDir) > alignTolerance)
            {
                if (since < 0f)
                {
                    // 还没到自己那一拍：只准原地转（转不动就等着），别平移搅乱队伍
                    m.TurnInPlace(departDir, turnInPlaceSpeed * r);
                    return;
                }

                if (m.CanTurnTo(departDir))
                {
                    m.TurnInPlace(departDir, turnInPlaceSpeed * r);
                    return;
                }

                m.CrabTowards(Corner(s, open), crabSpeed * r);
                return;
            }

            // 掉好头但还没到点：保持朝向等一等（早转完是常事，别抢跑打乱节拍）
            if (since < 0f) return;

            // ---- 2. 航行 ----
            // 只要还没到泊位就一直开，不按时间硬切 —— 被别的船挡了一会儿之后要能把时间补回来
            float remain = m.RemainingDistance(target);
            if (remain > 0.5f)
            {
                Vector3 corner = Corner(s, open);
                float timeLeft = Mathf.Max(0.35f, st - since);
                float speed = Mathf.Clamp(remain / timeLeft * navSpeedSlack, 1.2f, maxSailSpeed);

                // 折点切换在 NavigateVia 内部（走到折点附近就改发终点），所以**必须每帧都调**。
                // 早先写成「没在导航才调」，结果船一到折点就停在那儿 —— navigating 恒为 true，
                // 那句切终点的代码永远执行不到，整场看起来就是「一条船横移几米后原地不动」。
                m.NavigateVia(corner, target, speed);
                return;
            }

            // ---- 3. 到位：停稳，再原地摆正 ----
            if (m.IsNavigating) m.Halt();
            m.SnapPosition(target);

            if (Mathf.Abs(Mathf.DeltaAngle(m.CleanYaw, parkYaw)) > 0.5f)
            {
                m.SwingTo(parkYaw, turnInPlaceSpeed * r);
                return;
            }

            m.SetYaw(parkYaw);
        }

        /// <summary>L 形航线的折点（和 <see cref="EvalPath"/> 里的拐角一致）。</summary>
        static Vector3 Corner(Step s, bool open)
        {
            Vector3 S = new Vector3(s.sx, s.sy, s.sz);
            Vector3 E = new Vector3(s.ex, s.ey, s.ez);
            Vector3 from = open ? S : E;
            Vector3 to = open ? E : S;

            return s.axisFirst == 0
                ? new Vector3(to.x, from.y, from.z)
                : new Vector3(from.x, from.y, to.z);
        }

        static Vector3 DirFromYaw(float yawDeg)
        {
            float rad = yawDeg * Mathf.Deg2Rad;
            return new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad));
        }

        public static float Smooth(float x)
        {
            return x * x * (3f - 2f * x);
        }

        /// <summary>
        /// 计算路径上进度 u（0 = 并拢位，1 = 散开位）的位姿。
        /// 水平面内是「一段直线 + 四分之一圆弧 + 一段直线」。
        /// </summary>
        public static void EvalPath(Step s, float u, out Vector3 pos, out Vector3 euler)
        {
            Vector3 S = new Vector3(s.sx, s.sy, s.sz);
            Vector3 E = new Vector3(s.ex, s.ey, s.ez);

            euler = new Vector3(
                Mathf.LerpAngle(s.srx, s.erx, u),
                Mathf.LerpAngle(s.sry, s.ery, u),
                Mathf.LerpAngle(s.srz, s.erz, u));

            // 拐点：先走 X 就是 (终点X, 起点Z)，先走 Z 就是 (起点X, 终点Z)
            Vector3 C = s.axisFirst == 0
                ? new Vector3(E.x, S.y, S.z)
                : new Vector3(S.x, S.y, E.z);

            Vector3 a = C - S;
            Vector3 b = E - C;
            float la = new Vector2(a.x, a.z).magnitude;
            float lb = new Vector2(b.x, b.z).magnitude;

            // 某一段几乎没有长度，就没法倒角，退化成直线
            if (la < 0.05f || lb < 0.05f)
            {
                pos = Vector3.Lerp(S, E, u);
                return;
            }

            Vector3 dirA = new Vector3(a.x, 0f, a.z) / la;
            Vector3 dirB = new Vector3(b.x, 0f, b.z) / lb;

            float r = Mathf.Clamp(s.arc, 0f, Mathf.Min(la, lb) * 0.45f);
            if (r < 0.05f)
            {
                // 直角拐（不带圆弧）
                float l1 = la, l2 = lb, lt = l1 + l2;
                float d = u * lt;
                if (d <= l1) pos = S + dirA * d;
                else pos = C + dirB * (d - l1);
                pos.y = Mathf.Lerp(S.y, E.y, u);
                return;
            }

            Vector3 p1 = C - dirA * r;
            Vector3 p2 = C + dirB * r;
            float arcLen = r * Mathf.PI * 0.5f;
            float len1 = la - r;
            float totalLen = len1 + arcLen + (lb - r);
            float dist = u * totalLen;

            if (dist <= len1)
            {
                pos = S + dirA * dist;
            }
            else if (dist <= len1 + arcLen)
            {
                // 圆弧段：圆心在两条边的内侧
                Vector3 o = C + (dirB - dirA) * r;
                Vector3 v0 = p1 - o;
                Vector3 v1 = p2 - o;
                float sign = Mathf.Sign(Vector3.Cross(v0, v1).y);
                if (Mathf.Approximately(sign, 0f)) sign = 1f;
                float ang = 90f * sign * ((dist - len1) / arcLen);
                pos = o + Quaternion.AngleAxis(ang, Vector3.up) * v0;
            }
            else
            {
                pos = p2 + dirB * (dist - len1 - arcLen);
            }

            pos.y = Mathf.Lerp(S.y, E.y, u);
        }

        // ---------------- 调试 ----------------

        [ContextMenu("Debug 开桥")]
        void DebugOpen() => StartCoroutine(OpenRoutine());

        [ContextMenu("Debug 合桥")]
        void DebugClose() => StartCoroutine(CloseRoutine());

        [ContextMenu("Debug 立即散开")]
        void DebugInstantOpen() => SetInstant(true);

        [ContextMenu("Debug 立即并拢")]
        void DebugInstantClose() => SetInstant(false);

        [ContextMenu("Debug 打印编排摘要")]
        void DebugDump()
        {
            Load();
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("编排：共 " + steps.Count + " 条船，总时长 " + TotalDuration.ToString("F2") + " 秒");
            if (plan != null && plan.phases != null)
            {
                foreach (var p in plan.phases)
                    sb.AppendLine("  " + p.label + "  从 " + p.startTime.ToString("F2") + "s 起，"
                                  + (p.boats != null ? p.boats.Length : 0) + " 条");
            }
            Debug.Log(sb.ToString(), this);
        }
    }
}
