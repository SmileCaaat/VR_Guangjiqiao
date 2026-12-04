using System;
using System.Collections;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 广济桥浮桥的「启闭」演示动画。
    ///
    /// 开桥：桥板绕一端铰链掀起 → 桥板随下方的船一起沿桥轴（世界 Z）向两侧撑开，
    ///       中间露出一段水面，船可以过去；
    /// 合桥：反向 —— 船撑回来，桥板落回桥面。
    ///
    /// 为什么用脚本插值而不是 Animator：桥板和船都是场景里的静态网格，没有骨骼也没有剪辑，
    /// 直接按世界坐标算"绕铰链转多少度 + 往哪边平移多少米"最直观，也方便按现场船位微调；
    /// 每帧的位姿都由初始值重算，反复开关不会累积误差。
    /// </summary>
    [DisallowMultipleComponent]
    public class PuqiaoBridgeGate : MonoBehaviour
    {
        /// <summary>桥板抬起的那一端（另一端作为铰链）。</summary>
        public enum LiftEnd
        {
            /// <summary>抬 +Z（靠岸）的一端，铰链在远端。</summary>
            MaxZ = 0,
            /// <summary>抬 -Z（离岸）的一端，铰链在近端。</summary>
            MinZ = 1
        }

        /// <summary>这块桥板随哪一侧的船分开。</summary>
        public enum Side
        {
            PlusZ = 0,   // 往 +Z（靠岸）方向
            MinusZ = 1   // 往 -Z（离岸）方向
        }

        [Serializable]
        public class Flap
        {
            [Tooltip("要掀起的桥板")]
            public Transform plank;
            [Tooltip("抬起的那一端，另一端作为铰链")]
            public LiftEnd liftEnd = LiftEnd.MaxZ;
            [Tooltip("这块板跟着哪一侧的船分开（两块板通常一左一右）")]
            public Side side = Side.PlusZ;
        }

        [Header("桥板")]
        [SerializeField] Flap[] planks;
        [Tooltip("掀起角度（度）")]
        [SerializeField] float liftAngle = 72f;
        [SerializeField] float plankDuration = 1.0f;

        [Header("船只")]
        [Tooltip("撑开的船（一般就是被掀起桥板下面的那两条）")]
        [SerializeField] Transform[] boats;
        [Tooltip("向两侧撑开的距离（米），桥板和船用同一个值，保证板不会和船脱开")]
        [SerializeField] float spread = 1.3f;
        [Tooltip("撑开时船顺带的小幅偏转（度）")]
        [SerializeField] float boatYaw = 6f;
        [SerializeField] float boatDuration = 1.8f;
        [Tooltip("桥板掀起后等多久才开始撑船（秒）")]
        [SerializeField] float boatDelay = 0.2f;

        struct PlankState
        {
            public Transform t;
            public Vector3 pos;
            public Quaternion rot;
            public Vector3 pivot;
            public float angle;
            public float side;   // +1 / -1，沿世界 Z
        }

        struct BoatState
        {
            public Transform t;
            public Vector3 pos;
            public Quaternion rot;
            public float side;
            public float yaw;
        }

        PlankState[] plankStates;
        BoatState[] boatStates;
        bool captured;

        float lift;   // 0 平铺，1 完全掀起
        float part;   // 0 并拢，1 完全撑开

        /// <summary>浮桥是否处于完全开启的状态。</summary>
        public bool IsOpen { get; private set; }

        /// <summary>是否正在播动画（此时不要重复触发开/合）。</summary>
        public bool IsBusy { get; private set; }

        void Awake() => Capture();

        /// <summary>记录初始位姿、算出每块桥板的铰链点，之后所有开关都由这里重算。</summary>
        public void Capture()
        {
            int pc = planks != null ? planks.Length : 0;
            plankStates = new PlankState[pc];
            for (int i = 0; i < pc; i++)
            {
                var flap = planks[i];
                var tr = flap != null ? flap.plank : null;
                if (tr == null) continue;

                Bounds b;
                if (!TryGetBounds(tr, out b)) b = new Bounds(tr.position, Vector3.one * 0.1f);

                // 铰链取桥板端部包围盒中心：绕世界 X 轴转，桥板就像盖子一样翻起来
                float hingeZ = flap.liftEnd == LiftEnd.MaxZ ? b.min.z : b.max.z;

                plankStates[i] = new PlankState
                {
                    t = tr,
                    pos = tr.position,
                    rot = tr.rotation,
                    pivot = new Vector3(b.center.x, b.center.y, hingeZ),
                    // 抬 +Z 端 → 绕 +X 取负角；抬 -Z 端 → 取正角
                    angle = (flap.liftEnd == LiftEnd.MaxZ ? -1f : 1f) * liftAngle,
                    side = flap.side == Side.PlusZ ? 1f : -1f
                };
            }

            int bc = boats != null ? boats.Length : 0;
            boatStates = new BoatState[bc];

            // 船按"这一组船的中心"判断该往哪边撑
            float centerZ = 0f;
            int valid = 0;
            for (int i = 0; i < bc; i++)
            {
                if (boats[i] == null) continue;
                centerZ += boats[i].position.z;
                valid++;
            }
            if (valid > 0) centerZ /= valid;

            for (int i = 0; i < bc; i++)
            {
                var tr = boats[i];
                if (tr == null) continue;

                float side = tr.position.z >= centerZ ? 1f : -1f;
                boatStates[i] = new BoatState
                {
                    t = tr,
                    pos = tr.position,
                    rot = tr.rotation,
                    side = side,
                    yaw = side * boatYaw
                };
            }

            lift = 0f;
            part = 0f;
            captured = true;
            Apply();   // 录完立刻按"合桥"摆一次，避免录到一半开的姿态
        }

        static bool TryGetBounds(Transform t, out Bounds bounds)
        {
            var rends = t.GetComponentsInChildren<Renderer>(true);
            bounds = new Bounds(t.position, Vector3.zero);
            bool has = false;
            foreach (var r in rends)
            {
                if (r == null || !r.enabled) continue;
                if (!has)
                {
                    bounds = r.bounds;
                    has = true;
                }
                else
                {
                    bounds.Encapsulate(r.bounds);
                }
            }
            return has;
        }

        // ---------------- 对外接口 ----------------

        /// <summary>开桥：掀板 → 撑船。结束后 IsOpen = true。</summary>
        public IEnumerator OpenRoutine()
        {
            EnsureCapture();
            IsBusy = true;
            IsOpen = false;

            // 只配了船、没配桥板时（开场船开合演示）直接跳板这一步
            if (HasPlanks()) yield return Tween(0f, 1f, plankDuration, t => { lift = t; Apply(); });

            if (boatDelay > 0f) yield return new WaitForSeconds(boatDelay);
            yield return Tween(0f, 1f, boatDuration, t => { part = t; Apply(); });

            IsBusy = false;
            IsOpen = true;
        }

        /// <summary>合桥：船撑回来 → 桥板落下。结束后 IsOpen = false。</summary>
        public IEnumerator CloseRoutine()
        {
            EnsureCapture();
            IsBusy = true;

            yield return Tween(0f, 1f, boatDuration, t => { part = 1f - t; Apply(); });

            if (boatDelay > 0f) yield return null;

            if (HasPlanks()) yield return Tween(0f, 1f, plankDuration, t => { lift = 1f - t; Apply(); });

            IsBusy = false;
            IsOpen = false;
        }

        /// <summary>不播动画，直接把浮桥摆到开 / 合的状态（复位、预览用）。</summary>
        public void SetInstant(bool open)
        {
            EnsureCapture();
            lift = open ? 1f : 0f;
            part = open ? 1f : 0f;
            Apply();
            IsOpen = open;
            IsBusy = false;
        }

        /// <summary>OpenRoutine / CloseRoutine 里判定是否要等“掀板/落板”那一段。</summary>
        bool HasPlanks() => plankStates != null && plankStates.Length > 0;

        void EnsureCapture()
        {
            // 状态数组为空时也要重录，否则 domain reload 后 captured 残留 true 会变成"点了没反应"
            if (!captured || plankStates == null || boatStates == null) Capture();
        }

        /// <summary>按当前 lift / part 重算所有位姿（每次都从初始值算，不用增量，所以不会漂）。</summary>
        void Apply()
        {
            if (plankStates != null)
            {
                for (int i = 0; i < plankStates.Length; i++)
                {
                    var s = plankStates[i];
                    if (s.t == null) continue;

                    var q = Quaternion.AngleAxis(s.angle * lift, Vector3.right);
                    s.t.rotation = q * s.rot;
                    s.t.position = s.pivot + q * (s.pos - s.pivot) + new Vector3(0f, 0f, s.side * spread * part);
                }
            }

            if (boatStates != null)
            {
                for (int i = 0; i < boatStates.Length; i++)
                {
                    var s = boatStates[i];
                    if (s.t == null) continue;

                    s.t.position = s.pos + new Vector3(0f, 0f, s.side * spread * part);
                    s.t.rotation = s.rot * Quaternion.Euler(0f, s.yaw * part, 0f);
                }
            }
        }

        static IEnumerator Tween(float from, float to, float duration, Action<float> apply)
        {
            if (duration <= 0.01f)
            {
                apply(to);
                yield break;
            }

            float t = 0f;
            while (t < 1f)
            {
                t = Mathf.Min(1f, t + Time.deltaTime / duration);
                apply(Mathf.Lerp(from, to, Mathf.SmoothStep(0f, 1f, t)));
                yield return null;
            }
            apply(to);
        }

        // ---------------- 调试 ----------------

        [ContextMenu("Debug 开桥（立即）")]
        void DebugOpen() => SetInstant(true);

        [ContextMenu("Debug 合桥（立即）")]
        void DebugClose() => SetInstant(false);

        [ContextMenu("Debug 重录初始位姿")]
        void DebugRecapture()
        {
            captured = false;
            Capture();
        }
    }
}
