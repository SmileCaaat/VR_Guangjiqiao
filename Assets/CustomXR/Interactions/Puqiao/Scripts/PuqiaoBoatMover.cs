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

        PuqiaoBoatBuoyancy buoy;
        NavMeshAgent agent;

        /// <summary>船头在**本体局部空间**的方向（水平、已归一化）。</summary>
        Vector3 headDirLocal = Vector3.forward;
        bool hasHeadMarkers;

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
        Dictionary<PuqiaoBoatMover, float> baseline;
        float blockedTime;

        // ---- 诊断计数器（排查「船几乎不动」用，正常运行时只是几个 int 自增） ----
        public int DbgTicks, DbgMoved, DbgBlocked, DbgPending, DbgHalt;
        public float DbgDistance;

        void Awake()
        {
            buoy = GetComponent<PuqiaoBoatBuoyancy>();
            if (buoy == null) buoy = gameObject.AddComponent<PuqiaoBoatBuoyancy>();

            cleanPos = transform.position;
            cleanRot = transform.rotation;

            MeasureHead();
            MeasureFootprint();
            SetupAgent();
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

        void SetupAgent()
        {
            agent = GetComponent<NavMeshAgent>();
            if (agent == null) agent = gameObject.AddComponent<NavMeshAgent>();

            agent.updatePosition = false;
            agent.updateRotation = false;
            agent.updateUpAxis = false;
            agent.autoBraking = false;
            agent.acceleration = 25f;
            agent.angularSpeed = 0f;                 // 转向自己算
            agent.stoppingDistance = 0.1f;
            agent.radius = 0.6f;
            agent.height = 2f;
            agent.speed = 6f;
            agent.obstacleAvoidanceType = ObstacleAvoidanceType.NoObstacleAvoidance;
            agent.avoidancePriority = 50;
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

            bool newTarget = !navigating || (destination - target).sqrMagnitude > 0.25f;
            if (newTarget)
            {
                destination = target;

                // 折点跟起点/终点几乎重合时就没必要绕
                cornerPassed = (corner - target).sqrMagnitude < 1f
                               || (cleanPos - corner).sqrMagnitude < 1.44f;
                cornerPoint = corner;

                if (agent.isStopped) agent.isStopped = false;
                Vector3 first = cornerPassed ? target : corner;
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

            return Quaternion.LookRotation(worldDir.normalized, Vector3.up)
                   * Quaternion.Inverse(Quaternion.LookRotation(headDirLocal, Vector3.up));
        }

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

                    // 挪过去会压到邻船就停一停，等它让开（真实的船也是这么避让的）
                    if (CanGo(next, cleanRot))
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
            if (CanGo(cleanPos, next)) cleanRot = next;
        }

        void EnsureOnNavMesh()
        {
            if (agent == null) return;

            navPlaneY = PuqiaoWaterNavMesh.WaterY;

            NavMeshHit hit;
            Vector3 probe = new Vector3(cleanPos.x, navPlaneY, cleanPos.z);
            if (NavMesh.SamplePosition(probe, out hit, 8f, NavMesh.AllAreas))
            {
                navPlaneY = hit.position.y;
                agent.nextPosition = hit.position;
                // 设完 nextPosition 当帧 isOnNavMesh 可能还是旧值，先当它可用；
                // 真不可用时 SetDestination 会让 pathPending 一直挂着，Update 里会重新贴一次。
                agentReady = true;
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
