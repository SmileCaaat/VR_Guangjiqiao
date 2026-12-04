using System;
using System.Collections;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 桥板组的落位逻辑（以 QIAOBAN_n 整组为单位）：
    /// 1) 抓在手上靠近缺口时轻微磁吸，帮助对准；
    /// 2) 松手后一律吸附到缺口位姿并锁定（还原成可通行状态，即半蓝色提示所在的位置）。
    /// 目标位姿取自落位提示体 PlankGhost 的 transform（与闭合通行态完全一致）。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(XRGrabInteractable))]
    public class PlankPlacement : MonoBehaviour
    {
        [Header("目标")]
        [Tooltip("目标位姿，一般拖 Ghost_QIAOBAN_n（留空则按同组的 PlankGhost 自动查找）")]
        [SerializeField] Transform target;
        [Tooltip("同组的落位提示体，留空自动查找")]
        [SerializeField] PlankGhost ghost;

        [Header("松手吸附")]
        [Tooltip("松手时允许自动吸附的位置容差（世界米）")]
        [SerializeField] float snapRadius = 0.9f;
        [Tooltip("松手时允许自动吸附的朝向容差（度）")]
        [SerializeField] float snapAngle = 45f;
        [Tooltip("吸附动画时长（秒）")]
        [SerializeField] float snapDuration = 0.16f;

        [Header("手上的磁吸")]
        [Tooltip("抓在手上、靠近缺口时是否轻微吸过去")]
        [SerializeField] bool magnetWhileHeld = true;
        [Tooltip("磁吸强度（越大越黏）")]
        [SerializeField] float magnetPull = 9f;

        [Header("吸附策略")]
        [Tooltip("勾上 = 松手超出容差就退回拿取位；不勾 = 无论松手在哪都吸附到缺口（蓝色提示处）")]
        [SerializeField] bool returnToOriginOnMiss = false;
        [Tooltip("超出容差、需要强制吸附时，用更长的吸附时长让移动更自然")]
        [SerializeField] float farSnapDuration = 0.4f;
        [SerializeField] float returnDuration = 0.3f;

        public bool IsPlaced { get; private set; }
        public Transform Target => target;

        /// <summary>是否正被抓着（含吸附动画期间）</summary>
        public bool IsHeld => !IsPlaced && ((grab != null && grab.isSelected) || snapping);

        /// <summary>任意一组被抓着时为 true，用来只保留被抓那组的缺口提示</summary>
        public static bool AnyHeld
        {
            get
            {
                for (int i = 0; i < all.Count; i++)
                {
                    var p = all[i];
                    if (p != null && p.IsHeld) return true;
                }
                return false;
            }
        }

        static readonly System.Collections.Generic.List<PlankPlacement> all = new System.Collections.Generic.List<PlankPlacement>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { all.Clear(); }

        /// <summary>某组铺到位时触发（参数为该组的 PlankPlacement）</summary>
        public event Action<PlankPlacement> Placed;

        XRGrabInteractable grab;
        Rigidbody rb;
        Vector3 originPos;
        Quaternion originRot;
        Coroutine routine;
        bool snapping;

        void Awake()
        {
            grab = GetComponent<XRGrabInteractable>();
            rb = GetComponent<Rigidbody>();

            if (!all.Contains(this)) all.Add(this);

            if (target == null || ghost == null)
            {
                foreach (var g in FindObjectsByType<PlankGhost>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    if (g == null || g.Unit != transform) continue;
                    ghost = g;
                    if (target == null) target = g.transform;
                    break;
                }
            }

            if (grab != null)
            {
                grab.selectEntered.AddListener(OnGrabbed);
                grab.selectExited.AddListener(OnReleased);
            }

            // 兜底：万一没抓就拿（脚本调用），退回位置用当前位姿，不会跳到世界原点
            originPos = transform.position;
            originRot = transform.rotation;
        }

        void OnDestroy()
        {
            all.Remove(this);
            if (grab != null)
            {
                grab.selectEntered.RemoveListener(OnGrabbed);
                grab.selectExited.RemoveListener(OnReleased);
            }
        }

        void OnGrabbed(SelectEnterEventArgs args)
        {
            if (IsPlaced) return;
            if (routine != null) { StopCoroutine(routine); routine = null; }
            originPos = transform.position;
            originRot = transform.rotation;
        }

        void OnReleased(SelectExitEventArgs args)
        {
            if (IsPlaced || target == null) return;
            // 另一只手还抓着（双手搬运）时不判定松手
            if (grab != null && grab.isSelected) return;
            if (routine != null) { StopCoroutine(routine); routine = null; }

            float d = Vector3.Distance(transform.position, target.position);
            float a = Quaternion.Angle(transform.rotation, target.rotation);
            bool inRange = d <= snapRadius && a <= snapAngle;

            if (inRange || !returnToOriginOnMiss)
            {
                // 松手后一律回落到缺口 —— 也就是蓝色提示所在的可通行态位置，
                // 而不是待铺设态里木板原来的堆放位置。
                float dur = inRange
                    ? snapDuration
                    : Mathf.Lerp(snapDuration, Mathf.Max(snapDuration, farSnapDuration),
                                 Mathf.InverseLerp(snapRadius, snapRadius * 4f, d));
                routine = StartCoroutine(MoveTo(target.position, target.rotation, dur, true));
            }
            else
            {
                routine = StartCoroutine(MoveTo(originPos, originRot, returnDuration, false));
            }
        }

        void LateUpdate()
        {
            // 抓在手上、进入缺口范围时轻轻吸过去，方便对准
            if (!magnetWhileHeld || IsPlaced || target == null || routine != null) return;
            if (grab == null || !grab.isSelected) return;

            float d = Vector3.Distance(transform.position, target.position);
            if (d > snapRadius) return;
            if (Quaternion.Angle(transform.rotation, target.rotation) > snapAngle) return;

            float w = Mathf.InverseLerp(snapRadius, snapRadius * 0.45f, d);
            float t = 1f - Mathf.Exp(-magnetPull * Time.deltaTime * Mathf.Max(w, 0.05f));
            transform.SetPositionAndRotation(
                Vector3.Lerp(transform.position, target.position, t),
                Quaternion.Slerp(transform.rotation, target.rotation, t));
        }

        IEnumerator MoveTo(Vector3 pos, Quaternion rot, float duration, bool lockAfter)
        {
            snapping = true;
            // 等一帧，避免在被 XRI 事件调用的当帧改动交互状态
            yield return null;

            if (lockAfter && grab != null) grab.enabled = false;
            if (rb != null)
            {
                rb.isKinematic = true;
                rb.useGravity = false;
            }

            Vector3 p0 = transform.position;
            Quaternion q0 = transform.rotation;
            float time = 0f;
            duration = Mathf.Max(duration, 0.01f);
            while (time < duration)
            {
                time += Time.deltaTime;
                float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(time / duration));
                transform.SetPositionAndRotation(Vector3.Lerp(p0, pos, k), Quaternion.Slerp(q0, rot, k));
                yield return null;
            }

            transform.SetPositionAndRotation(pos, rot);
            routine = null;
            snapping = false;

            if (lockAfter) Lock();
        }

        void Lock()
        {
            IsPlaced = true;
            if (grab != null) grab.enabled = false;
            if (ghost != null) ghost.Hide();
            Placed?.Invoke(this);
            Debug.Log("[Puqiao] 桥板组到位：" + name, this);
        }
    }
}
