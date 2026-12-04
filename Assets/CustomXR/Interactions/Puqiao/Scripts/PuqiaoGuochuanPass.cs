using System.Collections;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 浮桥「过船」：等浮桥让开水道之后，把这一组船沿河往对岸开，一直开到远处去。
    ///
    /// 这组船在场景里是一个根节点 `guochuan`，下面挂了 4 条船（2 条大楼船 + 2 条小船），
    /// 相对位置是玩家自己摆的，脚本**只整体平移根节点**，不动内部任何一条船的位姿。
    ///
    /// 航线是世界坐标下的一条直线（默认沿 -X 往西开），不跟着根节点自身朝向走 ——
    /// 因为这组船里各条船朝向并不一致，按本地前向走会拐弯。
    /// </summary>
    [DisallowMultipleComponent]
    public class PuqiaoGuochuanPass : MonoBehaviour
    {
        [Header("航线")]
        [Tooltip("终点相对起点的世界偏移。默认往西 110 m：穿过渡口后继续开远，直到出画面")]
        [SerializeField] Vector3 farOffset = new Vector3(-110f, 0f, 0f);
        [Tooltip("到达终点后把自己关掉（默认不关，留在远处水面上）")]
        [SerializeField] bool disableAtEnd;

        [Header("速度")]
        [Tooltip("巡航速度（米/秒）。7 左右从东岸开到浮桥约 6~7 秒")]
        [SerializeField] float speed = 7f;
        [Tooltip("从静止加速到巡航速度用多久（秒）")]
        [SerializeField] float accelTime = 3f;

        [Header("水感")]
        [Tooltip("整体轻微上下起伏，看起来像浮在水上")]
        [SerializeField] bool bob = true;
        [SerializeField] float bobAmplitude = 0.05f;
        [SerializeField] float bobPeriod = 4.5f;

        [Header("调试")]
        [SerializeField] bool logTimeline;

        Vector3 basePos;
        bool baseCaptured;

        /// <summary>是否已经开过去了。</summary>
        public bool HasPassed { get; private set; }
        /// <summary>是否正在航行。</summary>
        public bool IsSailing { get; private set; }

        public float Distance => farOffset.magnitude;

        /// <summary>整段航行时长（秒），含加速段。</summary>
        public float TotalDuration
        {
            get
            {
                float v = Mathf.Max(0.1f, speed);
                float a = Mathf.Clamp(accelTime, 0f, Distance / v);
                return a + Mathf.Max(0f, (Distance - 0.5f * v * a) / v);
            }
        }

        void Awake()
        {
            Capture();
        }

        /// <summary>记下起点。第一次开始航行时会再记一次（玩家可能拖过位置）。</summary>
        void Capture()
        {
            basePos = transform.position;
            baseCaptured = true;
        }

        public void ResetToStart()
        {
            StopAllCoroutines();
            IsSailing = false;
            HasPassed = false;
            if (!baseCaptured) Capture();
            transform.position = basePos;
        }

        /// <summary>把船开走。重复调用只跑一次。</summary>
        public IEnumerator PassRoutine()
        {
            if (IsSailing || HasPassed) yield break;

            // 起点按「这一次真正开船之前」的位姿算，防止场景里挪过之后还用 Awake 记的旧坐标
            Capture();
            IsSailing = true;

            Vector3 dir = farOffset.sqrMagnitude > 0.0001f ? farOffset.normalized : Vector3.left;
            float dist = Distance;
            float v = Mathf.Max(0.1f, speed);
            float a = Mathf.Max(0.01f, accelTime);

            if (logTimeline)
                Debug.Log("[Guochuan] 起航，距 " + dist.ToString("F0") + " m，预计 "
                          + TotalDuration.ToString("F1") + " 秒", this);

            float elapsed = 0f;
            float travelled = 0f;

            while (travelled < dist)
            {
                float dt = Time.deltaTime;
                elapsed += dt;

                // 前 accelTime 秒线性加速到巡航速度，之后匀速
                float vNow = Mathf.Clamp01(elapsed / a) * v;
                travelled = Mathf.Min(dist, travelled + vNow * dt);

                Vector3 pos = basePos + dir * travelled;

                if (bob)
                {
                    float ph = Time.time * Mathf.PI * 2f / Mathf.Max(0.1f, bobPeriod);
                    pos += Vector3.up * (Mathf.Sin(ph) * bobAmplitude);
                }

                transform.position = pos;
                yield return null;
            }

            transform.position = basePos + dir * dist;
            HasPassed = true;
            IsSailing = false;

            if (logTimeline) Debug.Log("[Guochuan] 已开到远处，用时 " + elapsed.ToString("F1") + " 秒", this);

            if (disableAtEnd) gameObject.SetActive(false);
        }

        /// <summary>
        /// 不做动画，直接摆到航线上的某个进度（0 = 起点，1 = 终点）。调试 / 截图用。
        /// </summary>
        public void SetProgress(float t)
        {
            if (!baseCaptured) Capture();
            transform.position = basePos + farOffset * Mathf.Clamp01(t);
        }

        [ContextMenu("Debug 重置到起点")]
        void DebugReset() => ResetToStart();

        [ContextMenu("Debug 试航一次")]
        void DebugPlay() => StartCoroutine(PassRoutine());
    }
}
