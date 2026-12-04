using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 把拿到手的道具「焊」在腰间的挂点上，同时随时能用柄把它抓下来、放回去。
    ///
    /// 为什么不用 XRSocketInteractor：socket 一旦吸附就占住了 select，手柄再也抓不出来。
    ///
    /// 为什么不用「设一次 parent + 设一次 isKinematic」：
    /// 1) XRGrabInteractable 抓取时会记住当时的 kinematic 状态，松手再还原回去，
    ///    所以「挂着时 kinematic=true」的物体被抓起又松手，会被还原成 kinematic，
    ///    结果是停在半空（或者撞上别的复位逻辑，来回打架）。
    /// 2) 真实设备上 XR Rig 会瞬移（传送、快速转身、角色控制器位移），
    ///    Kinematic 刚体开着 Interpolation 时，视觉姿态会一帧一帧地落后于挂点，
    ///    表现为葫芦慢慢往下沉、甚至从腰上"掉"出去。
    ///
    /// 所以这里改成每帧在 LateUpdate 里强制对齐 + 强制 kinematic，
    /// 不管外部谁把状态改回去，下一帧都会被拉回腰间。
    /// </summary>
    [DisallowMultipleComponent]
    public class WaistHolster : MonoBehaviour
    {
        public enum HolsterState
        {
            Free,       // 自由状态：可以被拿在手上，也可以掉在地上
            Holstered,  // 焊在挂点上
            Returning   // 松手后正在吸回挂点
        }

        [Tooltip("腰间挂点，运行时由 Attach() 传入")]
        [SerializeField] Transform hook;
        [Tooltip("留空则自动取本物体上的 XRGrabInteractable")]
        [SerializeField] XRGrabInteractable grab;

        [Header("松手自动吸回")]
        [Tooltip("松手时葫芦离挂点在这个半径内（米）就自动吸回腰间，更远则正常掉在地上")]
        [SerializeField] float returnRadius = 0.55f;
        [Tooltip("吸回的动画时长（秒），设 0 为瞬间归位")]
        [SerializeField] float returnDuration = 0.12f;

        [Header("搬大件时让位")]
        [Tooltip("手里正搬着桥板时，把腰间道具自动收起来（隐藏外观 + 关碰撞 + 关抓取），松手立刻恢复。\n" +
                 "不这么做的话，抓板/挪板时手会先撞到腰间的葫芦，把动作顶掉。")]
        [SerializeField] bool yieldWhileCarryingPlank = true;

        Rigidbody body;

        // 让位用的缓存（只收集一次，别每帧 GetComponents）
        Renderer[] visuals;
        Collider[] hitboxes;
        bool suppressed;

        // 让「握点」正好落在挂点原点上的偏移（由 Attach 里的 attachTransform 反算）
        Vector3 anchorLocalPos;
        Quaternion anchorLocalRot;

        float returnTimer;
        Vector3 returnFromPos;
        Quaternion returnFromRot;

        // 挂载期间临时关掉 throwOnDetach：避免松手那一帧 XRITK 对着 kinematic 刚体算抛掷速度
        bool throwCached;
        bool throwSaved;

        public HolsterState State { get; private set; } = HolsterState.Free;

        public bool IsFree => State == HolsterState.Free;
        public bool IsHolstered => State == HolsterState.Holstered;
        public Transform Hook => hook;

        void Awake()
        {
            if (grab == null) grab = GetComponent<XRGrabInteractable>();
            body = GetComponent<Rigidbody>();
            visuals = GetComponentsInChildren<Renderer>(true);
            hitboxes = GetComponentsInChildren<Collider>(true);
        }

        void OnEnable()
        {
            if (grab != null)
            {
                grab.selectEntered.AddListener(OnGrabbed);
                grab.selectExited.AddListener(OnReleased);
            }
        }

        void OnDisable()
        {
            if (grab != null)
            {
                grab.selectEntered.RemoveListener(OnGrabbed);
                grab.selectExited.RemoveListener(OnReleased);
            }
            SetSuppressed(false);
        }

        // ---------------- 对外接口 ----------------

        /// <summary>
        /// 挂到指定挂点上并立刻吸到位。
        /// radius / duration 小于 0 表示沿用 Inspector 上的值。
        /// </summary>
        public void Attach(Transform target, float radius = -1f, float duration = -1f)
        {
            if (target == null) return;

            if (radius >= 0f) returnRadius = radius;
            if (duration >= 0f) returnDuration = duration;

            hook = target;
            ComputeAnchor();
            State = HolsterState.Holstered;
            Weld();
        }

        /// <summary>主动松绑，交还给物理（例如被扔出去后想让它彻底留在世界里）。</summary>
        public void Detach()
        {
            State = HolsterState.Free;
            RestoreThrow();
        }

        /// <summary>立刻吸回挂点；正在被手柄抓着时不响应。</summary>
        public void ReturnToHook()
        {
            if (hook == null) return;
            if (grab != null && grab.isSelected) return;

            transform.SetParent(hook, true);
            returnFromPos = transform.localPosition;
            returnFromRot = transform.localRotation;
            returnTimer = 0f;
            State = HolsterState.Returning;
            GrabThrowState();
            LockBody();
        }

        // ---------------- 内部 ----------------

        void LateUpdate()
        {
            if (State == HolsterState.Holstered) Weld();
            else if (State == HolsterState.Returning) StepReturn();

            UpdateYield();
        }

        /// <summary>
        /// 玩家手里搬着桥板时，把腰间这只道具整体收起来：
        /// 外观关掉（不挡视线）、碰撞体关掉（不顶手）、抓取关掉（不抢选择）。
        /// 板一放下立刻恢复，全程不动挂点、不改父子关系，所以不会影响「从腰间取酒」那条线。
        /// </summary>
        void UpdateYield()
        {
            if (!yieldWhileCarryingPlank) return;

            // 正被手柄抓着时绝不动它（关了抓取会把选中打断）
            bool selected = grab != null && grab.isSelected;
            SetSuppressed(!selected && PlankPlacement.AnyHeld);
        }

        void SetSuppressed(bool on)
        {
            if (suppressed == on) return;
            suppressed = on;

            if (visuals != null)
                foreach (var r in visuals) if (r != null) r.enabled = !on;
            if (hitboxes != null)
                foreach (var c in hitboxes) if (c != null) c.enabled = !on;
            if (grab != null) grab.enabled = !on;
        }

        /// <summary>让葫芦的握点（Attach 子节点）正好落在挂点原点上。</summary>
        void ComputeAnchor()
        {
            var attach = grab != null ? grab.attachTransform : null;
            if (attach != null)
            {
                anchorLocalRot = Quaternion.Inverse(attach.localRotation);
                anchorLocalPos = -(anchorLocalRot * attach.localPosition);
            }
            else
            {
                anchorLocalPos = Vector3.zero;
                anchorLocalRot = Quaternion.identity;
            }
        }

        /// <summary>每帧强制：父子关系 + 姿态 + kinematic，任何外部改动都会被拉回来。</summary>
        void Weld()
        {
            if (hook == null || !hook.gameObject.activeInHierarchy)
            {
                State = HolsterState.Free;
                RestoreThrow();
                return;
            }

            if (transform.parent != hook) transform.SetParent(hook, true);

            LockBody();

            transform.localPosition = anchorLocalPos;
            transform.localRotation = anchorLocalRot;
        }

        void StepReturn()
        {
            if (hook == null)
            {
                State = HolsterState.Free;
                RestoreThrow();
                return;
            }

            if (transform.parent != hook) transform.SetParent(hook, true);
            LockBody();

            returnTimer += Time.deltaTime;
            float k = returnDuration <= 0.0001f ? 1f : Mathf.Clamp01(returnTimer / returnDuration);
            float eased = k * k * (3f - 2f * k);          // smoothstep，起收都软一点

            transform.localPosition = Vector3.Lerp(returnFromPos, anchorLocalPos, eased);
            transform.localRotation = Quaternion.Slerp(returnFromRot, anchorLocalRot, eased);

            if (k >= 1f) State = HolsterState.Holstered;
        }

        /// <summary>挂载/吸回期间锁死物理：kinematic + 关重力 + 关插值（插值会让瞬移时视觉掉队）。</summary>
        void LockBody()
        {
            if (body == null) return;

            if (!body.isKinematic)
            {
                // 先清速度再切 kinematic，否则切完就没法改了
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                body.isKinematic = true;
            }
            if (body.useGravity) body.useGravity = false;
            if (body.interpolation != RigidbodyInterpolation.None)
                body.interpolation = RigidbodyInterpolation.None;
        }

        void GrabThrowState()
        {
            if (grab == null || throwCached) return;
            throwSaved = grab.throwOnDetach;
            grab.throwOnDetach = false;
            throwCached = true;
        }

        void RestoreThrow()
        {
            if (grab == null || !throwCached) return;
            grab.throwOnDetach = throwSaved;
            throwCached = false;
        }

        void OnGrabbed(SelectEnterEventArgs args)
        {
            // 抓起即脱离挂载，剩下交给 XRGrabInteractable（它自己会 SetParent(null)）
            State = HolsterState.Free;
            RestoreThrow();

            // 这一句跑在 XRGrabInteractable.Grab() 之前，趁它还没记下「抓取前是不是 kinematic」，
            // 先把刚体改成动态：否则松手时它会把 kinematic 原样还原，葫芦就扔不出去、僵在半空。
            if (body != null) body.isKinematic = false;
        }

        void OnReleased(SelectExitEventArgs args)
        {
            // 松手后要重新受重力，插值也开回来
            if (body != null)
                body.interpolation = RigidbodyInterpolation.Interpolate;

            if (hook == null) return;

            // 在腰边松手就自动吸回去；扔远了就让它留在地上
            if (Vector3.Distance(transform.position, hook.position) <= returnRadius)
                ReturnToHook();
        }
    }
}
