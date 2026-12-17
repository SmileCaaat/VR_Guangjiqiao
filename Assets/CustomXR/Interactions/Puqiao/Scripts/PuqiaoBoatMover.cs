using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 单条船的航行驱动：NavMeshAgent 负责算路和速度，本脚本负责「按船头朝向摆正船身」。
    ///
    /// 几个刻意的选择：
    /// - <c>agent.updatePosition = false</c>：让 Agent 只做导航计算，位置由我们写。
    ///   否则 Agent 每帧会把 Transform 的 y 拉到 NavMesh 平面上，和浮力打架，船会忽上忽下。
    /// - <c>agent.updateRotation = false</c>：船头的朝向不能直接用 <c>transform.forward</c>。
    ///   模型在 Tripo 里导出时船头方向五花八门（实测有的船头是 +Z，有的是 −X），
    ///   所以这里从场景里的 <c>Boathead</c> / <c>Boatstern</c> 两个标记反算船头方向，
    ///   再把「船头指向运动方向」翻译成船体的旋转。
    /// - 位置写完之后交给 <see cref="PuqiaoBoatBuoyancy.SetBase"/>，浮力在 LateUpdate 统一叠偏移。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(PuqiaoBoatBuoyancy))]
    public class PuqiaoBoatMover : MonoBehaviour
    {
        public const string HeadMarkerName = "Boathead";
        public const string SternMarkerName = "Boatstern";

        /// <summary>
        /// 原地掉头 / 停船摆正的默认角速度（度/秒）。
        /// 生成编排的编辑器工具要用同一个值算「掉头要占多少时间」，所以放成常量。
        /// </summary>
        public const float DefaultTurnSpeedDeg = 34f;

        [Header("转向")]
        [Tooltip("航行中的最大转向角速度（度/秒）。掉头另有专用速度，见 DefaultTurnSpeedDeg")]
        [SerializeField] float turnSpeedDeg = 45f;
        [Tooltip("慢速或接近终点时把转向放慢，避免到点前甩一下头")]
        [SerializeField] float turnSpeedSlowDeg = 18f;

        [Header("导航")]
        [Tooltip("判定到点的距离（米）")]
        [SerializeField] float arriveRadius = 0.45f;

        PuqiaoBoatBuoyancy buoyCache;
        NavMeshAgent agent;

        /// <summary>
        /// 浮力组件。**懒加载**：编辑模式下 AddComponent 不会立刻执行 Awake，
        /// 若只在 Awake 里取一次，编辑器工具（SetInstant / 出图）调用 SnapTo 时它就是 null。
        /// </summary>
        PuqiaoBoatBuoyancy buoy
        {
            get
            {
                if (buoyCache == null)
                {
                    buoyCache = GetComponent<PuqiaoBoatBuoyancy>();
                    if (buoyCache == null) buoyCache = gameObject.AddComponent<PuqiaoBoatBuoyancy>();
                }
                return buoyCache;
            }
        }

        /// <summary>船头在**本体局部空间**的方向（水平、已归一化）。</summary>
        Vector3 headDirLocal = Vector3.forward;
        bool hasHeadMarkers;

        /// <summary>这一趟的前向：+1 = 船头朝速度方向，−1 = 船尾朝速度方向（倒着开）。</summary>
        float frontSign = 1f;

        /// <summary>
        /// 航行段不判「会不会压到邻船」。密排船队要一起离位时，互相判「更挤」会集体死锁，
        /// 这一段改由 NavMesh 路线 + Agent 避让负责；原地掉头 / 撑篙 / 摆正仍然走 CanGo。
        /// </summary>
        bool sailThroughCrowd;

        /// <summary>给编排器用：Nav 模式下把航行段的船对船拦截关掉。</summary>
        public bool SailThroughCrowd
        {
            get => sailThroughCrowd;
            set => sailThroughCrowd = value;
        }

        Vector3 cleanPos;
        Quaternion cleanRot;
        Vector3 destination;
        /// <summary>航线折点（L 形的拐角）；已经在折点内侧时 <c>cornerPassed</c> 为 true。</summary>
        Vector3 cornerPoint;
        bool cornerPassed = true;
        float navPlaneY;
        bool navigating;
        bool agentReady;

        public bool IsNavigating => navigating;
        public bool HasHeadMarkers => hasHeadMarkers;
        public Vector3 Destination => destination;
        /// <summary>不含浮力偏移的位置。</summary>
        public Vector3 CleanPosition => cleanPos;
        /// <summary>不含浮力偏移的朝向。</summary>
        public Quaternion CleanRotation => cleanRot;

        /// <summary>船体占地（半宽/半长），用于船间避碰。</summary>
        public PuqiaoBoatClearance.Foot Footprint { get; private set; }
        /// <summary>轴心到最远角点的距离，避碰时用来粗筛。</summary>
        public float Reach => reach;

        float reach = 4f;

        /// <summary>
        /// 船体（渲染网格）相对轴心的竖直范围。判定「撞建筑」的盒子必须和船体实际高度一致：
        /// 早先固定用 <c>navPlaneY + 0.6 ± 1.2</c>，而 NavMesh 平面比船身高出 0.7 m 多，
        /// 盒子底面只到 −1.4，漏掉了桥墩在水线以下那一截（实测 Bridge_Pier_02 (67) 的碰撞网格
        /// 只有 y≈−1.75..−1.5 这一段），护栏对那条船整趟都判「没撞」，船就贴着桥墩磨了十几秒。
        /// </summary>
        float hullMinY = -0.9f, hullMaxY = 0.9f;
        Dictionary<PuqiaoBoatMover, float> baseline;
        float blockedTime;

        // ---- 诊断计数器（排查「船几乎不动」用，正常运行时只是几个 int 自增） ----
        public int DbgTicks, DbgMoved, DbgBlocked, DbgPending, DbgHalt;
        public float DbgDistance;

        void Awake()
        {
            // 浮力组件走懒加载属性，这里只消一次副作用：确保它存在
            _ = buoy;

            cleanPos = transform.position;
            cleanRot = transform.rotation;

            MeasureHead();
            MeasureFootprint();
            // **不在这里建 NavMeshAgent**：以前在 Awake 里 AddComponent，只要组件被提前挂进场景
            // （NavMesh 还没构建），就会刷一屏「Failed to create agent because there is no valid NavMesh」，
            // 而且创建失败的 Agent 之后一直不可用、船整场不动、收尾时集体瞬移。
            // 现在推迟到真正要导航（NavMesh 已就绪）时再建，见 EnsureAgent()。
        }

        /// <summary>按需创建 / 配置 NavMeshAgent。必须在 NavMesh 已存在之后调用。</summary>
        void EnsureAgent()
        {
            if (agent == null) agent = GetComponent<NavMeshAgent>();
            if (agent == null) agent = gameObject.AddComponent<NavMeshAgent>();

            agent.updatePosition = false;
            agent.updateRotation = false;
            agent.updateUpAxis = false;
            agent.autoBraking = false;
            agent.acceleration = 25f;
            agent.angularSpeed = 0f;                 // 转向自己算
            agent.stoppingDistance = 0.1f;
            agent.radius = 1.2f;                 // 与水面 NavMesh 的 agentRadius 一致，别比网格窄
            agent.height = 2f;
            agent.speed = 6f;
            // 航行段不做船间避让：并拢态本来就几十对船叠着，Agent 互相「礼貌让路」会把回程的船
            // 顶成一个大弧 —— 实测 Boat_02 (1) 合桥时被停在 (−17.9, 38.6) 的邻船挤到 x=−22.7 才绕回来，
            // 多跑 8 m、迟到 5 m，最后只能被 ForceSettle 瞬移回去。
            // 船对船的重叠在并拢态本来就是常态（玩家摆的），这里只保证不撞建筑（见 BlockedAt 护栏）。
            agent.obstacleAvoidanceType = ObstacleAvoidanceType.NoObstacleAvoidance;
            agent.avoidancePriority = 25 + Mathf.Abs(name.GetHashCode()) % 50;
        }

        void MeasureFootprint()
        {
            Footprint = PuqiaoBoatClearance.Measure(transform);

            if (Footprint.valid)
            {
                float rx = Mathf.Abs(Footprint.or) + Footprint.hr;
                float rz = Mathf.Abs(Footprint.of) + Footprint.hf;
                reach = Mathf.Sqrt(rx * rx + rz * rz);
            }
            else
            {
                reach = 4f;
            }

            // 船体竖直范围（取网格渲染器包围盒，不含粒子/拖尾之类）
            var rends = GetComponentsInChildren<Renderer>(true);
            bool hasY = false;
            float minY = 0f, maxY = 0f;
            for (int i = 0; i < rends.Length; i++)
            {
                var r = rends[i];
                if (r == null || !(r is MeshRenderer || r is SkinnedMeshRenderer)) continue;
                var b = r.bounds;
                if (!hasY) { minY = b.min.y; maxY = b.max.y; hasY = true; }
                else { minY = Mathf.Min(minY, b.min.y); maxY = Mathf.Max(maxY, b.max.y); }
            }
            if (hasY)
            {
                hullMinY = minY - transform.position.y;
                hullMaxY = maxY - transform.position.y;
                if (hullMaxY - hullMinY < 0.2f) { hullMinY = -0.9f; hullMaxY = 0.9f; }
            }
        }

        // ---------------- 避碰基线 ----------------

        public void ResetBaseline()
        {
            baseline = null;
            blockedTime = 0f;
            avoidanceRelaxed = false;
        }

        public void SetBaseline(PuqiaoBoatMover other, float gap)
        {
            if (baseline == null) baseline = new Dictionary<PuqiaoBoatMover, float>();
            baseline[other] = gap;
        }

        public float BaselineOf(PuqiaoBoatMover other)
        {
            if (baseline != null && baseline.TryGetValue(other, out float g)) return g;
            return 999f;
        }

        /// <summary>
        /// 被挡了多久（秒）。挡太久就放行 —— 两条船互相等会让整场卡死，
        /// 宁可让它们轻微擦一下，也不能让玩家看着船一动不动。
        /// </summary>
        const float MaxBlockedTime = 3.5f;

        /// <summary>
        /// 已经放宽到「允许挤一点穿过去」了。**一旦置位就不再撤销**，这一点很关键：
        /// 早先的写法是「放行的这一步把计时器清零」，结果下一步又被挡，又得重新等满
        /// MaxBlockedTime，船就变成「每 8 秒挪一小步」的蜗牛 ——
        /// 实测 60 秒只转 3.7°，180° 掉头要 48 分钟，整场看起来完全没动。
        ///
        /// 放宽不等于不管：可穿越深度被 <see cref="PuqiaoBoatClearance.HardFloor"/> 限制住，
        /// 最多压进去半米，不会横穿别人的船身。
        /// </summary>
        bool avoidanceRelaxed;

        bool CanGo(Vector3 pos, Quaternion rot)
        {
            if (!avoidanceRelaxed && blockedTime > MaxBlockedTime)
                avoidanceRelaxed = true;

            float cap = avoidanceRelaxed
                ? PuqiaoBoatClearance.HardFloor
                : float.PositiveInfinity;

            return !PuqiaoBoatClearance.WouldCollide(this, pos, rot, cap);
        }

        void OnEnable()
        {
            // 容器被 SetActive(false) 之后重新启用时，Agent 需要重新贴回 NavMesh
            agentReady = false;
        }

        void MeasureHead()
        {
            var head = transform.Find(HeadMarkerName);
            var stern = transform.Find(SternMarkerName);
            if (head == null || stern == null)
            {
                Debug.LogWarning("[BoatMover] " + name + " 缺少 Boathead / Boatstern，按 +Z 当船头", this);
                hasHeadMarkers = false;
                return;
            }

            Vector3 d = transform.InverseTransformVector(head.position - stern.position);
            d.y = 0f;
            if (d.sqrMagnitude < 1e-6f)
            {
                Debug.LogWarning("[BoatMover] " + name + " 的 Boathead/Boatstern 重合，按 +Z 当船头", this);
                hasHeadMarkers = false;
                return;
            }

            headDirLocal = d.normalized;
            hasHeadMarkers = true;
        }

        // ---------------- 对外 ----------------

        /// <summary>
        /// 开始向世界坐标 <paramref name="target"/> 航行。
        /// 重复调用同一个目标不会重置路径（每帧调也不会抖）。
        /// </summary>
        public void NavigateTo(Vector3 target, float speed)
        {
            NavigateVia(target, target, speed);
        }

        /// <summary>
        /// 经过折点 <paramref name="corner"/> 再到 <paramref name="target"/>。
        /// 编排的航线是「先横向让开、再顺桥向滑」的 L 形，如果直接给 NavMesh 终点，
        /// 它会走水面直线抄近路，反而横穿别人的泊位（实测新增 39 对碰撞）。
        /// 所以这里把折点当途经点，走出来的就是编排算好的那条线。
        /// </summary>
        public void NavigateVia(Vector3 corner, Vector3 target, float speed)
        {
            // 只在「还没贴到网格上」时重贴。这个方法现在每帧都会被调用，
            // 每帧 SamplePosition + 覆盖 nextPosition 会把 Update 里的推进搅乱。
            if (!agentReady) EnsureOnNavMesh();
            if (!agentReady)
            {
                // 还贴不到网格上：这一帧先不动，Update 会重试
                return;
            }

            agent.speed = Mathf.Max(0.2f, speed);

            bool sameTarget = (destination - target).sqrMagnitude <= 0.25f;
            bool newTarget = !navigating || !sameTarget;
            if (newTarget)
            {
                // 同一趟里折点一旦到过就一直算「已过」。navigating 中途被 IsStuck/Halt 打断后重新起航时，
                // 船已经离开折点 1.2 m，若按「现在离折点多远」重算会把目的地又设回折点 ——
                // 实测 Boat_03 (3) 在折点旁来回踱步 20 多秒、最后只能靠兜底瞬移。
                bool wasPassed = sameTarget && cornerPassed;
                destination = target;

                // 折点跟起点/终点几乎重合时就没必要绕
                cornerPassed = wasPassed
                               || (corner - target).sqrMagnitude < 1f
                               || (cleanPos - corner).sqrMagnitude < 1.44f;
                cornerPoint = corner;

                if (agent.isStopped) agent.isStopped = false;
                Vector3 first = cornerPassed ? target : corner;

                // 折点是按几何算的 L 形拐角，桥墩 / 房屋在水面网格上被挖成洞之后，
                // 有些拐点正好落在洞里 —— 直接 SetDestination 会失败，船就一条都不动，
                // 最后只能靠 ForceSettle 瞬移过去。这里先把它按到最近的水面上。
                NavMeshHit hit;
                if (NavMesh.SamplePosition(new Vector3(first.x, navPlaneY, first.z), out hit, 4f, NavMesh.AllAreas))
                {
                    first = new Vector3(hit.position.x, navPlaneY, hit.position.z);
                }
                else
                {
                    first = target;      // 拐点压根不在水面上，那就直接去终点，让 NavMesh 自己绕
                }

                agent.SetDestination(new Vector3(first.x, navPlaneY, first.z));
                navigating = true;
            }
            else
            {
                if (agent.isStopped) agent.isStopped = false;
            }

            if (!cornerPassed && (cleanPos - cornerPoint).sqrMagnitude < 1.44f)
            {
                cornerPassed = true;
                agent.SetDestination(new Vector3(destination.x, navPlaneY, destination.z));
            }
        }

        /// <summary>停船（保留当前位姿）。</summary>
        public void Halt()
        {
            if (agent != null && agent.isOnNavMesh)
            {
                agent.isStopped = true;
                agent.ResetPath();
            }
            navigating = false;
        }

        /// <summary>直接摆到某处（不播动画）。</summary>
        public void SnapTo(Vector3 pos, Quaternion rot)
        {
            Halt();
            cleanPos = pos;
            cleanRot = rot;
            transform.position = pos;
            transform.rotation = rot;
            buoy.SetBase(pos, rot);
        }

        /// <summary>按 JSON 里的 yaw 摆位。</summary>
        public void SnapToYaw(Vector3 pos, float yawDeg)
        {
            SnapTo(pos, Quaternion.Euler(0f, yawDeg, 0f));
        }

        /// <summary>只挪位置，保留当前朝向（到点吸附用）。</summary>
        public void SnapPosition(Vector3 pos)
        {
            cleanPos = pos;
            transform.position = pos;
            buoy.SetBase(cleanPos, cleanRot);
        }

        /// <summary>把船身转到指定 yaw。</summary>
        public void SetYaw(float yawDeg)
        {
            cleanRot = Quaternion.Euler(0f, yawDeg, 0f);
            transform.rotation = cleanRot;
            buoy.SetBase(cleanPos, cleanRot);
        }

        /// <summary>朝指定 yaw 平滑摆正，<paramref name="t"/> 是 0~1 的收敛进度。</summary>
        public void BlendYaw(float yawDeg, float t)
        {
            Quaternion want = Quaternion.Euler(0f, yawDeg, 0f);
            float k = 1f - Mathf.Exp(-Mathf.Lerp(2f, 14f, Mathf.Clamp01(t)) * Time.deltaTime);
            cleanRot = Quaternion.Slerp(cleanRot, want, k);
        }

        /// <summary>不含浮力偏移的当前朝向（度）。</summary>
        public float CleanYaw => cleanRot.eulerAngles.y;

        /// <summary>「船头指向 <paramref name="worldDir"/>」对应的船体旋转。</summary>
        Quaternion Facing(Vector3 worldDir)
        {
            worldDir.y = 0f;
            if (worldDir.sqrMagnitude < 1e-6f) return cleanRot;

            // frontSign = −1 时把「前向」换成船尾：船尾朝速度方向，也就是倒着开。
            Vector3 head = frontSign >= 0f ? headDirLocal : -headDirLocal;

            return Quaternion.LookRotation(worldDir.normalized, Vector3.up)
                   * Quaternion.Inverse(Quaternion.LookRotation(head, Vector3.up));
        }

        /// <summary>以**船头**朝前为前提的夹角（度，0~180）。用来决定这一趟该哪头朝前。</summary>
        float RawHeadingError(Vector3 worldDir)
        {
            worldDir.y = 0f;
            if (worldDir.sqrMagnitude < 1e-6f) return 0f;

            Quaternion want = Quaternion.LookRotation(worldDir.normalized, Vector3.up)
                              * Quaternion.Inverse(Quaternion.LookRotation(headDirLocal, Vector3.up));
            return Quaternion.Angle(cleanRot, want);
        }

        /// <summary>
        /// 定这一趟「哪头朝前」：船头正过去要转的角度 &gt; 90° 就干脆倒着开，让船尾在前。
        ///
        /// 并拢态船距只有 1.3~2.8 m、船宽 5.3 m，原地掉头在几何上就不可能（实测 42 条里只有 6 条转得开）。
        /// 既然只要「船头或船尾有一个在前」，那就选转向小的那一侧，掉头这一拍可以整个省掉。
        /// 定完一整趟不变，中途不来回换，否则船会在水道上扭来扭去。
        /// </summary>
        public void ChooseFacing(Vector3 worldDir)
        {
            frontSign = RawHeadingError(worldDir) <= 90f ? 1f : -1f;
        }

        /// <summary>当前前向符号：+1 船头朝前，−1 船尾朝前。</summary>
        public float FrontSign => frontSign;

        /// <summary>船头与 <paramref name="worldDir"/> 的夹角（度，0~180）。</summary>
        public float HeadingError(Vector3 worldDir)
        {
            return Quaternion.Angle(cleanRot, Facing(worldDir));
        }

        /// <summary>
        /// **原地**掉头：只转不走，返回剩余夹角（度）。用来做「先掉头、再出发」。
        /// 位置一米都不动，所以不会在转向过程中蹭到旁边的船；要是转过去会压到邻船就先不转，
        /// 等它让开（blockedTime 记着等了多久，免得两条船互相干等把整场卡住）。
        /// </summary>
        public float TurnInPlace(Vector3 worldDir, float degPerSec)
        {
            if (navigating) Halt();

            Quaternion want = Facing(worldDir);
            Quaternion next = Quaternion.RotateTowards(cleanRot, want, Mathf.Max(1f, degPerSec) * Time.deltaTime);

            if (CanGo(cleanPos, next)) { cleanRot = next; blockedTime = 0f; }
            else blockedTime += Time.deltaTime;

            buoy.SetBase(cleanPos, cleanRot);
            return Quaternion.Angle(cleanRot, want);
        }

        /// <summary>
        /// **原地**摆正到某个 yaw（到位之后靠泊用），返回剩余角度（度）。
        /// </summary>
        public float SwingTo(float yawDeg, float degPerSec)
        {
            if (navigating) Halt();

            Quaternion want = Quaternion.Euler(0f, yawDeg, 0f);
            Quaternion next = Quaternion.RotateTowards(cleanRot, want, Mathf.Max(1f, degPerSec) * Time.deltaTime);

            if (CanGo(cleanPos, next)) { cleanRot = next; blockedTime = 0f; }
            else blockedTime += Time.deltaTime;

            buoy.SetBase(cleanPos, cleanRot);
            return Quaternion.Angle(cleanRot, want);
        }

        /// <summary>
        /// 现在原地转成船头朝 <paramref name="worldDir"/> 会不会压到别人。
        ///
        /// 只试两个姿态（转一半、转到位），不是逐帧试扫掠 —— 逐帧试的话，密排的船永远转不了，
        /// 因为「船头扫过邻船身侧」这件事在这一排里是几何上必然的。
        /// 试终点姿态就够用：终点姿态不压人，说明那个位置真的有转身的空间。
        /// </summary>
        public bool CanTurnTo(Vector3 worldDir)
        {
            Quaternion want = Facing(worldDir);
            return CanGo(cleanPos, Quaternion.RotateTowards(cleanRot, want, 55f))
                   && CanGo(cleanPos, want);
        }

        /// <summary>
        /// **只平移不转向**（船夫撑篙离岸的样子）：朝 <paramref name="target"/> 挪一小步，船身朝向保持不变。
        /// 用在「原地转不开、得先撑到开阔水面才能掉头」的场合。
        /// </summary>
        public void CrabTowards(Vector3 target, float speed)
        {
            if (navigating) Halt();
            target.y = cleanPos.y;

            Vector3 d = target - cleanPos;
            d.y = 0f;
            if (d.sqrMagnitude < 1e-6f) return;

            float step = Mathf.Max(0.2f, speed) * Time.deltaTime;
            Vector3 next = cleanPos + d.normalized * Mathf.Min(step, d.magnitude);

            if (CanGo(next, cleanRot)) { cleanPos = next; blockedTime = 0f; }
            else blockedTime += Time.deltaTime;

            buoy.SetBase(cleanPos, cleanRot);
        }

        /// <summary>改巡航速度（每帧按剩余距离/剩余时间调速时用）。</summary>
        public void SetSpeed(float speed)
        {
            if (agent != null) agent.speed = Mathf.Max(0.2f, speed);
        }

        /// <summary>已经到点了没。</summary>
        public bool HasArrived()
        {
            if (!navigating) return true;
            if (agent.pathPending) return false;
            if ((cleanPos - destination).magnitude <= arriveRadius) return true;
            return agent.remainingDistance <= arriveRadius;
        }

        /// <summary>到 <paramref name="target"/> 还剩多远（没在导航时退回直线距离）。</summary>
        /// <summary>
        /// 离泊位已经很近，但 NavMesh 里没有能走过去的路径（泊位压在障碍洞的边缘上）。
        ///
        /// 这种船会一直"想开最后两米"，agent 却规划不出路径，整场就卡在这 1~2 m 上，
        /// 最后只能靠 ForceSettle 瞬移 —— 表现出来就是"大部分船到最后突然一起跳过去"。
        /// 判出来交给调用方直接吸附，反而看不出破绽。
        /// </summary>
        public bool ArrivalBlocked(Vector3 target, float tolerance)
        {
            if (agent == null || !agent.isOnNavMesh) return false;
            if (agent.pathPending) return false;
            if (agent.hasPath && agent.remainingDistance > 0.2f) return false;

            float d = Vector2.Distance(new Vector2(cleanPos.x, cleanPos.z), new Vector2(target.x, target.z));
            return d <= tolerance;
        }

        public float RemainingDistance(Vector3 target)
        {
            float straight = (cleanPos - target).magnitude;
            // 还没过折点：剩下的 = 到折点 + 折点到泊位
            if (navigating && !cornerPassed)
            {
                float viaCorner = (cleanPos - cornerPoint).magnitude + (cornerPoint - target).magnitude;
                return Mathf.Min(straight, viaCorner);
            }

            if (!navigating) return straight;
            float path = agent.isOnNavMesh ? agent.remainingDistance : straight;
            if (float.IsInfinity(path) || float.IsNaN(path)) path = straight;
            return Mathf.Min(straight, path);
        }

        // ---------------- 每帧推进 ----------------

        void Update()
        {
            if (agent == null) return;

            if (navigating && !agentReady) EnsureOnNavMesh();

            if (navigating && agentReady)
            {
                DbgTicks++;
                // 先告诉 Agent 我们在哪，它才能给出这一帧的期望速度
                agent.nextPosition = new Vector3(cleanPos.x, navPlaneY, cleanPos.z);

                Vector3 v = agent.desiredVelocity;
                v.y = 0f;

                if (agent.pathPending) DbgPending++;

                // autoBraking 关掉之后 Agent 会在终点附近来回蹭，到了就直接收工
                if (!agent.pathPending && (cleanPos - destination).sqrMagnitude < 0.09f)
                {
                    DbgHalt++;
                    Halt();
                }
                else if (!agent.pathPending && IsStuck(v))
                {
                    // 路径算不出来或者被卡住：直接收工，交给调用方吸附到终点
                    DbgHalt++;
                    Halt();
                }
                else if (v.sqrMagnitude > 0.0004f)
                {
                    float step = v.magnitude * Time.deltaTime;
                    Vector3 dir = v.normalized;
                    Vector3 next = cleanPos + dir * step;

                    // 挪过去会压到邻船就停一停，等它让开（真实的船也是这么避让的）。
                    // Nav 模式下这条不再拦：并拢态本身就有十几对船叠着 0.6~0.7 m，
                    // 而船队又是两三条并行出发，前后船还没拉开就互判「更挤了」，
                    // 结果整排船一条都出不去（实测到位数全程卡在 9/42）。
                    // 航行段交给 NavMesh 的路线 + Agent 的避让，原地动作仍然走 CanGo。
                    bool ok = sailThroughCrowd || CanGo(next, cleanRot);

                    // 船体比 NavMesh 的圆半径长得多（半宽最大 3.5 m、半径只有 1.2 m）：
                    // 贴着桥墩洞边滑过去时，船头/船尾仍可能扫进建筑。这里对船体真实矩形做一层兜底 ——
                    // 要撞就不硬顶，先左右偏转找条缝；实在没路就停这一帧。
                    // 已经在建筑里时（比如起点就压线）也照样找缝：原来那版直接放行，会一路往深处钻。
                    if (ok && BlockedAt(next, cleanRot))
                    {
                        bool alreadyIn = BlockedAt(cleanPos, cleanRot);
                        bool found = false;
                        for (int k = 1; k <= 5 && !found; k++)
                        {
                            float ang = k * 20f;
                            for (int sgn = -1; sgn <= 1 && !found; sgn += 2)
                            {
                                Vector3 alt = Quaternion.Euler(0f, sgn * ang, 0f) * dir;
                                Vector3 cand = cleanPos + alt * step;
                                if (!BlockedAt(cand, cleanRot)) { next = cand; dir = alt; found = true; }
                            }
                        }
                        if (!found && !alreadyIn) ok = false;
                    }

                    if (ok)
                    {
                        cleanPos = next;
                        blockedTime = 0f;
                        DbgMoved++;
                        DbgDistance += step;
                        FaceTowards(dir, v.magnitude);
                    }
                    else
                    {
                        DbgBlocked++;
                        blockedTime += Time.deltaTime;
                    }
                }
            }

            buoy.SetBase(cleanPos, cleanRot);
        }

        /// <summary>连续几帧都不动就当成卡住（避免整整一幕都在原地空转）。</summary>
        int stuckFrames;
        bool IsStuck(Vector3 v)
        {
            if (v.sqrMagnitude > 0.0004f) { stuckFrames = 0; return false; }
            stuckFrames++;
            return stuckFrames > 30;
        }

        void FaceTowards(Vector3 worldDir, float speed)
        {
            worldDir.y = 0f;
            if (worldDir.sqrMagnitude < 1e-6f) return;

            // 把「船头指向 dir」翻译成船体该有的旋转
            Quaternion want = Facing(worldDir);

            float degPerSec = Mathf.Lerp(turnSpeedSlowDeg, turnSpeedDeg, Mathf.InverseLerp(0.5f, 6f, speed));
            Quaternion next = Quaternion.RotateTowards(cleanRot, want, degPerSec * Time.deltaTime);
            if (CanGo(cleanPos, next) && (BlockedAt(cleanPos, cleanRot) || !BlockedAt(cleanPos, next)))
                cleanRot = next;
        }

        /// <summary>
        /// 给定位姿下船体矩形会不会插进建筑的真实网格（和 NavMesh 挖洞用同一份障碍）。
        /// 先用包围盒粗筛，只有靠近建筑才去查 MeshCollider —— 大部分帧、大部分船根本走不到物理查询。
        /// </summary>
        bool BlockedAt(Vector3 pos, Quaternion rot)
        {
            if (!PuqiaoWaterNavMesh.IsBuilt) return false;
            var obstacles = PuqiaoWaterNavMesh.Obstacles;
            if (obstacles == null || obstacles.Count == 0) return false;

            float hr = Footprint.valid ? Footprint.hr : 1.5f;
            float hf = Footprint.valid ? Footprint.hf : 3.0f;
            float orr = Footprint.valid ? Footprint.or : 0f;
            float off = Footprint.valid ? Footprint.of : 0f;

            Vector3 fwd = rot * Vector3.forward;
            Vector3 right = rot * Vector3.right;
            Vector3 c = pos + right * orr + fwd * off;
            float rx = Mathf.Abs(fwd.x) * hf + Mathf.Abs(right.x) * hr;
            float rz = Mathf.Abs(fwd.z) * hf + Mathf.Abs(right.z) * hr;

            bool near = false;
            for (int i = 0; i < obstacles.Count; i++)
            {
                var col = obstacles[i];
                if (col == null) continue;
                var b = col.bounds;
                if (Mathf.Abs(c.x - b.center.x) > b.extents.x + rx) continue;
                if (Mathf.Abs(c.z - b.center.z) > b.extents.z + rz) continue;
                near = true;
                break;
            }
            if (!near) return false;

            // 高度用船体自己的竖直范围（留 5 cm 余量），和上面测 hullMinY/hullMaxY 同一套口径
            float cy = pos.y + (hullMinY + hullMaxY) * 0.5f;
            float hy = Mathf.Max(0.35f, (hullMaxY - hullMinY) * 0.5f + 0.05f);

            var hits = Physics.OverlapBox(
                new Vector3(c.x, cy, c.z),
                new Vector3(hr + 0.03f, hy, hf + 0.03f),
                rot, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits.Length; i++)
                if (PuqiaoWaterNavMesh.IsObstacle(hits[i])) return true;
            return false;
        }

        void EnsureOnNavMesh()
        {
            // NavMesh 还没建就别凭空造 Agent（会创建失败并留下坏组件）
            if (!PuqiaoWaterNavMesh.IsBuilt) { agentReady = false; return; }

            navPlaneY = PuqiaoWaterNavMesh.WaterY;

            NavMeshHit hit;
            Vector3 probe = new Vector3(cleanPos.x, navPlaneY, cleanPos.z);
            if (NavMesh.SamplePosition(probe, out hit, 8f, NavMesh.AllAreas))
            {
                navPlaneY = hit.position.y;
                EnsureAgent();
                if (agent == null) { agentReady = false; return; }

                if (!agent.isOnNavMesh)
                {
                    // 第一次贴网 / 被挪动过：用 Warp 把它真正放上 NavMesh
                    if (!agent.Warp(hit.position)) { agentReady = false; return; }
                }
                agent.nextPosition = hit.position;
                agentReady = agent.isOnNavMesh;
            }
            else
            {
                agentReady = false;
            }
        }

        // ---------------- 编辑器辅助 ----------------

        [ContextMenu("Debug 打印船头方向")]
        void DebugHead()
        {
            MeasureHead();
            string s = "[BoatMover] " + name + "\n  船头局部方向 = " + headDirLocal.ToString("F3")
                       + (hasHeadMarkers ? "（来自 Boathead/Boatstern）" : "（默认 +Z）")
                       + "\n  当前世界朝向 = " + transform.forward.ToString("F2");
            Debug.Log(s, this);
        }
    }
}
