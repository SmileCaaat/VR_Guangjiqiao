using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 船只的水面浮力**视觉**表现：上下起伏 + 轻微横摇/纵摇/偏摆。
    ///
    /// 为什么不用 Rigidbody + 浮力采样：
    /// 场景里光浮桥这一片就有五十多条船，每帧做水体采样和刚体积分在 VR 里太贵；
    /// 而且船只的开合是由 <see cref="PuqiaoBoatChoreography"/> 按时间轴精确写位姿的，
    /// 刚体会和它抢同一个 Transform。所以这里只做**叠加偏移**，不改物理。
    ///
    /// 偏移写在**局部空间**，不是世界空间 —— 这样父节点整体挪动时（比如
    /// <see cref="PuqiaoGuochuanPass"/> 平移 `guochuan` 根节点），子船会自动跟着走，
    /// 浮力只负责在它自己的 localPosition 上加减那几厘米，不会把船钉在原地。
    ///
    /// 与编排的关系：
    /// - 静止船什么都不用管，<c>Awake</c> 记下当前位姿当基准，然后自己晃；
    /// - 被编排驱动的船每帧调用 <see cref="SetBase"/> 把「干净位姿」（世界坐标）交进来，
    ///   <c>LateUpdate</c> 再统一把偏移叠上去。这样不会出现两套逻辑互相覆盖、
    ///   或者偏移被反复乘进去导致船越晃越远。
    /// </summary>
    [DisallowMultipleComponent]
    public class PuqiaoBoatBuoyancy : MonoBehaviour
    {
        [Header("起伏")]
        [SerializeField] bool enableBob = true;
        [Tooltip("上下起伏的幅度（米）。内河浮船 5~8 cm 就够，太大像在漂")]
        [SerializeField] float bobAmplitude = 0.06f;
        [SerializeField] float periodMin = 3.6f;
        [SerializeField] float periodMax = 6.4f;

        [Header("摇摆（度）")]
        [Tooltip("横摇：绕船身长轴左右晃")]
        [SerializeField] float rollDeg = 1.3f;
        [Tooltip("纵摇：船头船尾上下点头")]
        [SerializeField] float pitchDeg = 0.8f;
        [Tooltip("偏摆：船头缓慢左右摆一点，别让它像钉在水里")]
        [SerializeField] float yawDeg = 0.5f;

        [Header("调试")]
        [SerializeField] bool logOnAwake;

        Vector3 baseLocalPos;
        Quaternion baseLocalRot;
        bool captured;

        float t0;
        float bobPeriod, rollPeriod, pitchPeriod, yawPeriod;
        float bobPhase, rollPhase, pitchPhase, yawPhase;

        /// <summary>是否已被外部脚本接管基准位姿（编排 / 过船脚本）。</summary>
        public bool ExternallyDriven { get; private set; }

        /// <summary>当前叠加的起伏偏移（世界竖直方向的局部等价量），供调试。</summary>
        public float CurrentBob { get; private set; }

        void Awake()
        {
            Capture();
            if (logOnAwake) Debug.Log("[Buoyancy] " + name + " 基准 " + transform.position.ToString("F2"), this);
        }

        void OnEnable()
        {
            if (!captured) Capture();
        }

        /// <summary>以当前本地位姿作为新的基准（静止船、或编辑器里挪过之后）。</summary>
        public void Capture()
        {
            baseLocalPos = transform.localPosition;
            baseLocalRot = transform.localRotation;
            captured = true;

            t0 = Time.time;
            bobPeriod = Random.Range(periodMin, Mathf.Max(periodMin, periodMax));
            rollPeriod = Random.Range(periodMin * 1.15f, Mathf.Max(periodMin * 1.15f, periodMax * 1.45f));
            pitchPeriod = Random.Range(periodMin * 0.9f, Mathf.Max(periodMin * 0.9f, periodMax * 1.1f));
            yawPeriod = Random.Range(periodMin * 1.7f, Mathf.Max(periodMin * 1.7f, periodMax * 2.3f));

            bobPhase = Random.value * Mathf.PI * 2f;
            rollPhase = Random.value * Mathf.PI * 2f;
            pitchPhase = Random.value * Mathf.PI * 2f;
            yawPhase = Random.value * Mathf.PI * 2f;
        }

        /// <summary>
        /// 外部驱动方（编排、过船）每帧把「不含浮力」的**世界**位姿交进来。
        /// 之后 <c>LateUpdate</c> 只负责在这个基准上叠偏移。
        /// </summary>
        public void SetBase(Vector3 worldPos, Quaternion worldRot)
        {
            if (!captured) Capture();

            var p = transform.parent;
            if (p != null)
            {
                baseLocalPos = p.InverseTransformPoint(worldPos);
                baseLocalRot = Quaternion.Inverse(p.rotation) * worldRot;
            }
            else
            {
                baseLocalPos = worldPos;
                baseLocalRot = worldRot;
            }

            ExternallyDriven = true;
        }

        /// <summary>临时关掉（例如做精确对齐截图时）。</summary>
        public void SetBobEnabled(bool on) => enableBob = on;

        void LateUpdate()
        {
            if (!captured) return;

            if (!enableBob)
            {
                Apply(0f, 0f, 0f, 0f);
                return;
            }

            float t = Time.time - t0;
            float bob = Mathf.Sin(t / bobPeriod * Mathf.PI * 2f + bobPhase) * bobAmplitude;
            float roll = Mathf.Sin(t / rollPeriod * Mathf.PI * 2f + rollPhase) * rollDeg;
            float pitch = Mathf.Sin(t / pitchPeriod * Mathf.PI * 2f + pitchPhase) * pitchDeg;
            float yaw = Mathf.Sin(t / yawPeriod * Mathf.PI * 2f + yawPhase) * yawDeg;

            CurrentBob = bob;
            Apply(bob, pitch, yaw, roll);
        }

        void Apply(float bob, float pitch, float yaw, float roll)
        {
            var p = transform.parent;

            // 世界竖直方向换算到父级的局部方向：父级本身有旋转/缩放也不会歪
            Vector3 upLocal = p != null ? p.InverseTransformVector(Vector3.up) : Vector3.up;

            transform.localPosition = baseLocalPos + upLocal * bob;
            transform.localRotation = baseLocalRot * Quaternion.Euler(pitch, yaw, roll);
        }

        // ---------------- 编辑器辅助 ----------------

        [ContextMenu("Debug 重新捕获基准位姿")]
        void DebugCapture() => Capture();
    }
}
