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
    [DefaultExecutionOrder(-200)]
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

        [Header("样条线路径（放样线）")]
        [Tooltip("优先让船按场景里的 PuqiaoBoatSpline 样条线行驶（每个控制点都能在 Scene 视图里拖）；" +
                 "关掉则退回 NavMesh / 解析路径。找不到某条船的样条线时，那条船自动退回解析路径")]
        [SerializeField] bool useSplinePaths = true;
        [Tooltip("样条模式下的参考航速（m/s）：单船时长 = 样条长度 / 该速度，并夹在下面两个时长之间")]
        [SerializeField] float splineSpeed = 1.8f;
        [Tooltip("单船最短时长（秒）")]
        [SerializeField] float splineMinDuration = 3f;
        [Tooltip("单船最长时长（秒）")]
        [SerializeField] float splineMaxDuration = 9f;
        [Tooltip("样条模式下的最大转向角速度（度/秒）")]
        [SerializeField] float splineTurnSpeed = 85f;
        [Tooltip("勾上 = 纯平移（全程保持泊位朝向不转向）；不勾（默认）= 散开时船头（Boathead）朝行进方向、" +
                 "回来时整段直接倒放（原样倒退回泊位，不重新掉头）")]
        [SerializeField] bool straightTranslate = false;

        [Header("导航（NavMeshAgent，仅 useSplinePaths 关闭时使用）")]
        [Tooltip("用 NavMesh 导航代替解析路径：船头（Boathead）朝运动方向开")]
        [SerializeField] bool useNavAgent = false;
        [Tooltip("速度余量，>1 让船稍早到，避免被时间轴追着瞬移")]
        [SerializeField] float navSpeedSlack = 1.05f;
        [Tooltip("最高航速（m/s）。宁可晚到也不要开成快艇")]
        [SerializeField] float maxSailSpeed = 5.5f;
        [Tooltip("水面 NavMesh 覆盖范围（世界 XZ 中心与尺寸），要盖住所有船的航行范围")]
        [SerializeField] Vector2 navAreaCenter = new Vector2(-10f, 5f);
        [SerializeField] Vector2 navAreaSize = new Vector2(300f, 300f);

        [Header("掉头 / 靠泊")]
        [Tooltip("允许船尾在前：起航时选转向小的那一头朝前，转不过去的船直接倒着开，掉头这一拍整个省掉")]
        [SerializeField] bool allowReverseFacing = false;
        [Tooltip("原地掉头的角速度（度/秒）。只有转到位才开始走，所以船不会边漂边扭头")]
        [SerializeField] float turnInPlaceSpeed = PuqiaoBoatMover.DefaultTurnSpeedDeg;
        [Tooltip("对准容差（度）：船头与出发航向夹角小于它就算掉好头了")]
        [SerializeField] float alignTolerance = 6f;
        [Tooltip("撑篙离岸的速度（m/s）：原地转不开时先平着撑出去找空间，慢一点才像人撑的")]
        [SerializeField] float crabSpeed = 2.4f;
        [Tooltip("计划时间跑完之后，最多再等多久让被挡的船停稳（秒）。等超时就直接吸附到泊位")]
        [SerializeField] float settleGrace = 8f;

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
        /// <summary>这一遍是否已经选过前向（船头在前 or 船尾在前）。每一趟开/合桥都要重选。</summary>
        readonly List<bool> facedPicked = new List<bool>();

        // ---------------- 样条线模式（每船一条放样线） ----------------

        /// <summary>与 steps 同序：每条船的样条线；没有对应样条线时为 null（退回解析路径）。</summary>
        readonly List<PuqiaoBoatSpline> stepSpline = new List<PuqiaoBoatSpline>();
        /// <summary>与 steps 同序：这一模式下单船航行时长（秒，未乘 rate）。</summary>
        readonly List<float> stepDuration = new List<float>();
        /// <summary>样条模式当前（或最近一次写入）的世界位置 / 朝向，不含浮力起伏。</summary>
        readonly List<Vector3> posePos = new List<Vector3>();
        readonly List<Quaternion> poseRot = new List<Quaternion>();
        /// <summary>样条模式的平滑朝向（每帧朝切线方向转），以及这一趟选定的前向（0=未选，±1）。</summary>
        readonly List<Quaternion> splineRot = new List<Quaternion>();
        readonly List<int> splineFace = new List<int>();
        /// <summary>船上的浮力组件（有就通过 SetBase 驱动，没有就直接写 Transform）。</summary>
        readonly List<PuqiaoBoatBuoyancy> buoyOf = new List<PuqiaoBoatBuoyancy>();
        /// <summary>船头在船体局部空间的方向（从 Boathead/Boatstern 反算，水平归一化）。</summary>
        readonly List<Vector3> headLocal = new List<Vector3>();
        readonly List<bool> hasHead = new List<bool>();
        /// <summary>当前是否走样条线（至少有船配到了样条线）。</summary>
        bool splineMode;

        /// <summary>当前是否按样条线行驶。</summary>
        public bool UsingSplines => splineMode;

        /// <summary>配到样条线的船数（调试 / 自检用）。</summary>
        public int SplineCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < stepSpline.Count; i++) if (stepSpline[i] != null) n++;
                return n;
            }
        }

        static string SplineKey(string group, string name, int dupIndex) => group + "|" + name + "|" + dupIndex;

        /// <summary>浮桥是否处于散开（开桥）状态。</summary>
        public bool IsOpen { get; private set; }
        /// <summary>是否正在播动画。</summary>
        public bool IsPlaying { get; private set; }
        /// <summary>动画何时结束（用于和语音排队）。</summary>
        public float BusyUntil { get; private set; }
        /// <summary>整场时长（秒），数据没加载时为 0。</summary>
        public float TotalDuration => PlanDuration / Mathf.Max(0.01f, speedScale);

        /// <summary>
        /// 编排表算出来的原始总时长（**不受 `speedScale` 影响**）。
        /// 开场流程用它按「语音说到第几句」反算这一遍该跑多快。
        ///
        /// 样条模式下要按**当前样条长度**重算（玩家可能改过路径、改过速度），
        /// 不能用 JSON 里写死的 totalDuration。
        /// </summary>
        public float PlanDuration
        {
            get
            {
                if (plan == null || plan.phases == null) Load();
                if (plan == null || plan.phases == null) return 0f;

                float total = 0f;
                for (int i = 0; i < steps.Count; i++)
                {
                    float dur = (i < stepDuration.Count) ? stepDuration[i] : steps[i].duration;
                    float start = (i < openStart.Count) ? openStart[i] : 0f;
                    total = Mathf.Max(total, start + dur);
                }
                if (total <= 0f) total = plan.totalDuration;
                return total;
            }
        }

        void Awake()
        {
            Load();
            if (useNavAgent && !splineMode) EnsureNav();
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

        /// <summary>丢掉缓存的编排表，下次用到时重新从 planAsset 解析。</summary>
        public void ReloadPlan()
        {
            plan = null;
            Load();
        }

        void Load()
        {
            // **不能只看 plan == null**：一旦某次解析到的是空/半截文件，
            // 缓存里就留下一个 phases == null 的空对象，之后重新生成 JSON 也不会再读，
            // 表现为「换了编排但船一动不动」。所以这里见到空表就重解析。
            if (planAsset != null && (plan == null || plan.phases == null || plan.phases.Length == 0))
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
            facedPicked.Clear();

            stepSpline.Clear();
            stepDuration.Clear();
            posePos.Clear();
            poseRot.Clear();
            splineRot.Clear();
            splineFace.Clear();
            buoyOf.Clear();
            headLocal.Clear();
            hasHead.Clear();
            splineMode = false;

            // 收集场景里的样条线，按「group|boat|dupIndex」建索引
            Dictionary<string, PuqiaoBoatSpline> splineMap = null;
            if (useSplinePaths)
            {
                splineMap = new Dictionary<string, PuqiaoBoatSpline>();
                foreach (var sp in FindObjectsByType<PuqiaoBoatSpline>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                {
                    if (sp == null) continue;
                    string k = SplineKey(sp.group, sp.boatName, sp.dupIndex);
                    if (!splineMap.ContainsKey(k)) splineMap.Add(k, sp);
                }
            }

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

                    float turnDeg = allowReverseFacing ? 0f : Mathf.Abs(Mathf.DeltaAngle(s.sry, dYaw));
                    float parkDeg = allowReverseFacing ? 0f : Mathf.Abs(Mathf.DeltaAngle(aYaw, s.ery));
                    float turn = turnDeg / Mathf.Max(1f, turnInPlaceSpeed);
                    float park = parkDeg / Mathf.Max(1f, turnInPlaceSpeed);

                    // 生成器写出来的 duration = 航行 + 靠泊（**不含原地掉头**，掉头在起航时刻之前）。
                    // 这里把航行段还原出来，用于「剩余距离 / 剩余时间」调速。
                    float sail = Mathf.Max(0.6f, s.duration - park);

                    turnTimePlan.Add(turn);
                    parkTimePlan.Add(park);
                    sailTimePlan.Add(sail);
                    facedPicked.Add(false);

                    stepSpline.Add(null);   // 下面按实际长度决定是否采用（零长度 = 原地不动的船）

                    // ---- 样条线 ----
                    PuqiaoBoatSpline sp = null;
                    if (splineMap != null)
                    {
                        string k = SplineKey(s.group, s.name, s.dupIndex);
                        if (!splineMap.TryGetValue(k, out sp)) sp = null;
                    }
                    // 退化样条（起终点重合，船本来就不动）不当作样条驱动，免得朝向被零切线带歪
                    if (sp != null && sp.Length > 0.05f)
                    {
                        stepSpline[stepSpline.Count - 1] = sp;
                        splineMode = true;
                        float len = sp.Length;
                        float dur = Mathf.Clamp(len / Mathf.Max(0.05f, splineSpeed),
                                                splineMinDuration, splineMaxDuration);
                        stepDuration.Add(dur);
                    }
                    else
                    {
                        stepDuration.Add(s.duration);
                    }

                    splineRot.Add(t.rotation);
                    splineFace.Add(0);
                    posePos.Add(t.position);
                    poseRot.Add(t.rotation);
                    buoyOf.Add(t.GetComponent<PuqiaoBoatBuoyancy>());

                    Vector3 hl = Vector3.forward;
                    bool hh = false;
                    var head = t.Find(PuqiaoBoatMover.HeadMarkerName);
                    var stern = t.Find(PuqiaoBoatMover.SternMarkerName);
                    if (head != null && stern != null)
                    {
                        Vector3 d = t.InverseTransformVector(head.position - stern.position);
                        d.y = 0f;
                        if (d.sqrMagnitude > 1e-6f) { hl = d.normalized; hh = true; }
                    }
                    headLocal.Add(hl);
                    hasHead.Add(hh);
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

        /// <summary>
        /// 按「分组路径 + 名字 + 第几个同名」定位船，重名船靠 dupIndex 区分。
        ///
        /// **组名必须定位在民国区**：QINGCHAO 下有一整套同名船组（x 相差 44341），
        /// 用 `GameObject.Find("Guangjiqiao/FUQIAO/FUCHUAN")` 这种短路径会命中清朝区那份，
        /// 于是开桥动的是远处的船。这里先走完整路径（推荐数据里直接写 `MINGGUO/...`），
        /// 命中结果还得确认确实在 MINGGUO 下，否则按叶子名在民国区里重找一次。
        /// </summary>
        static Transform Resolve(Step s)
        {
            Transform root = null;

            var direct = GameObject.Find(s.group);
            if (direct != null && IsUnderMinguo(direct.transform)) root = direct.transform;

            if (root == null)
            {
                var found = PuqiaoRefs.Find(s.group);
                if (found != null) root = found;
            }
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

        /// <summary>这个节点是不是民国区（MINGGUO 子树）里的。</summary>
        static bool IsUnderMinguo(Transform t)
        {
            var area = PuqiaoRefs.AreaRoot;
            if (area == null) return true;
            while (t != null)
            {
                if (t == area) return true;
                t = t.parent;
            }
            return false;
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

            // 先把起点摆正，避免第一帧从别处瞬移过来。
            // 样条模式只补位置、不强行拧朝向：船在上一趟结束时可能倒着停（船尾在前），
            // 若照搬 SetInstant 的设计朝向会在合桥起手瞬间原地翻 180°。
            if (IsOpen != open)
            {
                if (splineMode) EnsureAtStart(open);
                else SetInstant(!open);
            }

            bool navDriven = useNavAgent && !splineMode;

            float rate = rateOverride > 0f ? rateOverride : Mathf.Max(0.01f, speedScale);
            float total = 0f;
            for (int i = 0; i < steps.Count; i++)
                total = Mathf.Max(total, openStart[i] + stepDuration[i]);
            total /= rate;

            BuildSchedule(open, total, rate);

            // 每一趟（开桥 / 合桥）都要重新决定哪头朝前 —— 出发方向是反的，上一趟的选择不能沿用。
            for (int i = 0; i < facedPicked.Count; i++) facedPicked[i] = false;
            for (int i = 0; i < splineFace.Count; i++) splineFace[i] = 0;

            IsPlaying = true;
            BusyUntil = Time.time + total;

            // 避碰基线：以「出发位姿」和「泊位姿」两端里更宽松的那个为准（仅 Nav 模式用）
            if (navDriven && movers.Count == steps.Count)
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

                // 航行段不做船对船拦截：密排船队一起离位时会集体死锁（见 Mover.sailThroughCrowd）。
                for (int i = 0; i < movers.Count; i++)
                    if (movers[i] != null) movers[i].SailThroughCrowd = true;
            }

            DebugWorstGap = 999f;
            DebugWorstPair = "";
            DebugWorstExcess = -999f;
            DebugWorstExcessPair = "";
            DebugWorsenedPairs = 0;
            DebugDeepPairs = 0;

            if (logTimeline)
                Debug.Log("[BoatChoreography] " + (open ? "开桥" : "合桥") + " 开始，预计 " + total.ToString("F2") + " 秒，共 " + steps.Count + " 条船"
                          + (splineMode ? "（样条线 " + SplineCount + " 条）" : ""), this);

            float t = 0f;
            while (t < total)
            {
                t += Time.deltaTime;
                Apply(t, open, rate);
                yield return null;
            }

            // 真实感优先：被别的船挡过的那些会晚到，这里等它们真的停稳再收工，
            // 最多再等 settleGrace 秒（再久就强制吸附，避免两条船互相干等卡死）。
            // 样条线是解析求值、精确到位，不需要这段等待。
            if (navDriven)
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

            if (navDriven) PuqiaoBoatClearance.End();

            IsOpen = open;
            IsPlaying = false;
        }

        /// <summary>所有船都到泊位、朝向也摆正了没。</summary>
        bool AllSettled(bool open)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                if (IsSplineStep(i)) continue;                      // 样条线精确到位

                var m = (i < movers.Count) ? movers[i] : null;
                if (m == null) continue;

                var s = steps[i];
                Vector3 target = open
                    ? new Vector3(s.ex, s.ey, s.ez)
                    : new Vector3(s.sx, s.sy, s.sz);
                float parkYaw = open ? s.ery : s.sry;

                if ((m.CleanPosition - target).sqrMagnitude > 0.36f) return false;

                // 允许船尾在前时不摆正朝向（桥板左右对称，差 180° 不影响搭板）。
                // 这里要是还按设计朝向判，倒着停的船永远"没停稳"，每趟都白等满 settleGrace。
                if (!allowReverseFacing && Mathf.Abs(Mathf.DeltaAngle(m.CleanYaw, parkYaw)) > 2f) return false;
            }
            return true;
        }

        /// <summary>收工：把还在半路的船直接摆到终点（Nav 模式等超时之后才用；样条模式只是补写最终位姿）。</summary>
        void ForceSettle(bool open)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                var s = steps[i];

                // ---- 样条线：终点由曲线 0 / 1 端精确定义 ----
                if (IsSplineStep(i))
                {
                    var sp = stepSpline[i];
                    Vector3 target = sp.Evaluate(open ? 1f : 0f);
                    // 保持航行结束时的朝向（已沿终点切线摆好），不要在这里硬拧回设计朝向——会瞬间翻船头
                    Quaternion rot = poseRot[i];
                    SetPose(i, target, rot);
                    continue;
                }

                // ---- 非 Nav 的解析路径（降级分支） ----
                if (!useNavAgent)
                {
                    EvalPath(s, open ? 1f : 0f, out Vector3 pos, out Vector3 euler);
                    SetPose(i, pos, Quaternion.Euler(euler));
                    continue;
                }

                // ---- Nav 模式 ----
                var m = (i < movers.Count) ? movers[i] : null;
                if (m == null) continue;

                Vector3 navTarget = open
                    ? new Vector3(s.ex, s.ey, s.ez)
                    : new Vector3(s.sx, s.sy, s.sz);

                if ((m.CleanPosition - navTarget).sqrMagnitude > 0.36f)
                {
                    // 位置差得多：直接摆过去。允许倒着停的就别顺手把朝向拧 180°（会看到船原地转一下）。
                    if (allowReverseFacing) m.SnapPosition(navTarget);
                    else m.SnapToYaw(navTarget, open ? s.ery : s.sry);
                }
                else if (!allowReverseFacing)
                {
                    m.SetYaw(open ? s.ery : s.sry);
                }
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
                float dur = stepDuration[i] / rate;
                playStart[i] = open ? start : Mathf.Max(0f, total - (start + dur));
            }
        }

        /// <summary>不播动画，直接摆到并拢 / 散开状态。</summary>
        public void SetInstant(bool open)
        {
            Load();
            bool navDriven = useNavAgent && !splineMode;
            if (navDriven && movers.Count != steps.Count) EnsureNav();

            for (int i = 0; i < steps.Count; i++)
            {
                var tr = targets[i];
                if (tr == null) continue;

                Vector3 pos;
                Vector3 euler;
                if (IsSplineStep(i))
                {
                    // 端点以样条线为准，朝向仍用设计朝向
                    pos = stepSpline[i].Evaluate(open ? 1f : 0f);
                    euler = open
                        ? new Vector3(steps[i].erx, steps[i].ery, steps[i].erz)
                        : new Vector3(steps[i].srx, steps[i].sry, steps[i].srz);
                }
                else
                {
                    EvalPath(steps[i], open ? 1f : 0f, out pos, out euler);
                }
                var rot = Quaternion.Euler(euler);

                var m = (navDriven && i < movers.Count) ? movers[i] : null;
                if (m != null) m.SnapTo(pos, rot);
                else SetPose(i, pos, rot);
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

                if (IsSplineStep(i))
                {
                    ApplySpline(i, s, stepSpline[i], t - playStart[i], open, rate);
                    continue;
                }

                var m = (useNavAgent && i < movers.Count) ? movers[i] : null;
                if (m != null)
                {
                    ApplyNav(i, s, m, t - playStart[i], open, rate);
                    continue;
                }

                float dur = Mathf.Max(0.001f, stepDuration[i] / rate);
                float p = Mathf.Clamp01((t - playStart[i]) / dur);
                float u = open ? p : 1f - p;
                EvalPath(s, Smooth(u), out Vector3 pos, out Vector3 euler);
                SetPose(i, pos, Quaternion.Euler(euler));
            }

            if (measureGaps) SampleGaps();
        }

        // ---------------- 样条线模式（放样线） ----------------

        bool IsSplineStep(int i) => i >= 0 && i < stepSpline.Count && stepSpline[i] != null;

        /// <summary>
        /// 统一写位姿：船上有浮力组件就走 <see cref="PuqiaoBoatBuoyancy.SetBase"/>（由它在 LateUpdate 叠起伏），
        /// 否则直接写 Transform。同时记下内部基准位姿，供下一帧/下一趟判断用。
        /// </summary>
        void SetPose(int i, Vector3 pos, Quaternion rot)
        {
            if (i < 0 || i >= targets.Count) return;
            if (i < posePos.Count) posePos[i] = pos;
            if (i < poseRot.Count) poseRot[i] = rot;

            // 只有**启用中**的浮力组件才会在 LateUpdate 里把基准位姿落到 Transform 上；
            // 场景里这批船的浮力组件是禁用状态（开场弃用时关过），把位姿交给禁用组件
            // 等于石沉大海 —— 船身一动不动（内部 posePos 在变，看起来像"没移动"）。
            var b = (i < buoyOf.Count) ? buoyOf[i] : null;
            if (b != null && b.isActiveAndEnabled)
            {
                b.SetBase(pos, rot);
            }
            else
            {
                var tr = targets[i];
                if (tr != null)
                {
                    tr.position = pos;
                    tr.rotation = rot;
                }
            }
        }

        Vector3 CurrentPos(int i) => (i >= 0 && i < posePos.Count) ? posePos[i] : targets[i].position;
        Quaternion CurrentRot(int i) => (i >= 0 && i < poseRot.Count) ? poseRot[i] : targets[i].rotation;

        /// <summary>
        /// 开播前把不在出发端的船摆回起点（样条端点）。已经在起点附近的船保持当前朝向不动 ——
        /// 合桥起手时船还保持着上一趟结束的朝向（可能倒着停），强行拧回设计朝向会瞬间翻 180°。
        /// </summary>
        void EnsureAtStart(bool open)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                var tr = targets[i];
                if (tr == null) continue;
                var s = steps[i];

                Quaternion parkRot = Quaternion.Euler(0f, s.sry, 0f);
                Vector3 startPos;
                if (IsSplineStep(i)) startPos = stepSpline[i].Evaluate(open ? 0f : 1f);
                else EvalPath(s, open ? 0f : 1f, out startPos, out _);

                if ((CurrentPos(i) - startPos).sqrMagnitude > 0.04f)
                    SetPose(i, startPos, CurrentRot(i));
                if (i < splineRot.Count) splineRot[i] = CurrentRot(i);
                if (i < splineFace.Count) splineFace[i] = 0;
            }
        }

        /// <summary>
        /// <paramref name="frontSign"/> = +1 船头朝 <paramref name="worldDir"/>，−1 船尾朝前（倒着开）。
        /// 与 <see cref="PuqiaoBoatMover"/> 的朝向换算同一套（模型导出朝向五花八门，靠 Boathead/Boatstern 反算）。
        /// </summary>
        Quaternion FacingRotation(int i, Vector3 worldDir, int frontSign)
        {
            worldDir.y = 0f;
            if (worldDir.sqrMagnitude < 1e-8f) return CurrentRot(i);
            Vector3 head = (i < headLocal.Count) ? headLocal[i] : Vector3.forward;
            if (frontSign < 0) head = -head;
            return Quaternion.LookRotation(worldDir.normalized, Vector3.up)
                   * Quaternion.Inverse(Quaternion.LookRotation(head, Vector3.up));
        }

        /// <summary>
        /// 样条线单船驱动：
        /// 1. 未到自己的起步时刻：停在起点（样条 0 或 1 端）；
        /// 2. 散开（open）：船头（Boathead 指向）朝行进方向，按样条切线平滑转向；
        /// 3. 回来（close）：整段直接倒放 —— 位置沿同一条样条倒着走，朝向照搬散开时对应位置的朝向
        ///    （不重新掉头，船尾在前倒退回泊位）；
        /// 4. 到位：停在样条另一端，保持航行结束时的朝向（不再硬拧回设计朝向）。
        /// straightTranslate=true 时退化为全程不转向的纯平移。
        /// </summary>
        void ApplySpline(int i, Step s, PuqiaoBoatSpline sp, float since, bool open, float rate)
        {
            float dur = Mathf.Max(0.05f, stepDuration[i] / rate);
            Vector3 startPos = sp.Evaluate(open ? 0f : 1f);

            if (straightTranslate)
            {
                if (since < 0f)
                {
                    Vector3 hold = (CurrentPos(i) - startPos).sqrMagnitude > 0.04f ? startPos : CurrentPos(i);
                    SetPose(i, hold, CurrentRot(i));
                    return;
                }
                float pq = Mathf.Clamp01(since / dur);
                float eq = Mathf.SmoothStep(0f, 1f, pq);
                float uq = open ? eq : 1f - eq;
                Vector3 posq = pq >= 1f ? sp.Evaluate(open ? 1f : 0f) : sp.Evaluate(uq);
                SetPose(i, posq, CurrentRot(i));
                return;
            }

            if (since < 0f)
            {
                // 出发前：停在起点，朝向保持不动（不预先摆正，免得原地拧一下）
                if ((CurrentPos(i) - startPos).sqrMagnitude > 0.04f)
                    SetPose(i, startPos, CurrentRot(i));
                if (i < splineRot.Count) splineRot[i] = CurrentRot(i);
                if (i < splineFace.Count) splineFace[i] = 0;
                return;
            }

            float p = Mathf.Clamp01(since / dur);
            float e = Mathf.SmoothStep(0f, 1f, p);
            float u = open ? e : 1f - e;

            Vector3 pos = sp.Evaluate(u);
            if (p >= 1f) pos = sp.Evaluate(open ? 1f : 0f);

            // 散开时的前进方向（u 增大方向）取水平切线。
            // 回来时沿用同一个方向函数、只是 u 递减 —— 即「散开动画倒放」，朝向按原片倒着放。
            Vector3 dir = sp.Tangent(u);
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-8f)
            {
                float u0 = Mathf.Max(0f, u - 0.01f);
                float u1 = Mathf.Min(1f, u + 0.01f);
                dir = sp.Evaluate(u1) - sp.Evaluate(u0);
                dir.y = 0f;
            }
            if (dir.sqrMagnitude < 1e-8f)
            {
                dir = sp.Evaluate(1f) - sp.Evaluate(0f);
                dir.y = 0f;
            }
            if (dir.sqrMagnitude < 1e-8f) dir = CurrentRot(i) * Vector3.forward;

            // 船头朝前：用 Boathead/Boatstern 反算模型头向（FacingRotation 里处理导出朝向差异）
            Quaternion want = FacingRotation(i, dir, +1);

            if (splineFace[i] == 0)
            {
                splineFace[i] = 1;
                splineRot[i] = CurrentRot(i);
            }

            float degPerSec = Mathf.Max(1f, splineTurnSpeed) * Mathf.Max(0.01f, rate);
            splineRot[i] = Quaternion.RotateTowards(splineRot[i], want, degPerSec * Time.deltaTime);

            SetPose(i, pos, splineRot[i]);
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

            Vector3 departDir = DirFromYaw(departYaw);

            // 「船头或船尾有一个在前」：这一趟第一次动之前选一次，整趟不变。
            // 选完 HeadingError 就以选中那头为准，下面的掉头段判定为"已经对准"，直接开走 ——
            // 转不过去的船不用掉头、也不用撑篙，倒着出去就行。
            if (allowReverseFacing && !facedPicked[i])
            {
                m.ChooseFacing(departDir);
                facedPicked[i] = true;
            }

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
            // allowReverseFacing（Nav 模式）下这段整个退役：船头船尾任选一头在前后，不需要「对准出发方向」。
            // 否则船沿 NavMesh 路线拐了一下、航向偏离 departDir 超过 6° 时，这里会误判成「还没掉好头」，
            // 把船一路 CrabTowards 拉回折点 —— 实测 Boat_03 (3) 在拐点与泊位之间来回被拽了 20 多秒，
            // 最后只能靠兜底瞬移。
            if (!allowReverseFacing && m.HeadingError(departDir) > alignTolerance)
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
            if (remain > 0.5f && !m.ArrivalBlocked(target, 2.5f))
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

            // 允许倒着开的那些船，到泊位就停，不再为了对齐设计朝向原地转半圈 ——
            // 桥板落在船上是左右对称的，朝向差 180° 不影响搭板，反而省掉一次「到位了还在拧屁股」。
            if (allowReverseFacing) return;

            if (Mathf.Abs(Mathf.DeltaAngle(m.CleanYaw, parkYaw)) > 0.5f)
            {
                m.SwingTo(parkYaw, turnInPlaceSpeed * r);
                return;
            }

            m.SetYaw(parkYaw);
        }

        /// <summary>
        /// L 形航线的折点（和 <see cref="EvalPath"/> 里的拐角一致）。
        ///
        /// 注意：合桥走的就是开桥那条 L 形**原路退回**，折点是同一个点，不能镜像成另一个角。
        /// 早先按 open 取「先 X 后 Z」的两种角，合桥等于走了另一条 L：Boat_02 (1) 回程要先横穿
        /// 到 (−10.44, 45.60)，那个角正压在 Bridge_Pier_02 (67) 上，船一路顶在桥墩西侧空转 12 秒，
        /// 最后靠 ForceSettle 瞬移回去。
        /// </summary>
        static Vector3 Corner(Step s, bool open)
        {
            Vector3 S = new Vector3(s.sx, s.sy, s.sz);
            Vector3 E = new Vector3(s.ex, s.ey, s.ez);

            return s.axisFirst == 0
                ? new Vector3(E.x, S.y, S.z)
                : new Vector3(S.x, S.y, E.z);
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
