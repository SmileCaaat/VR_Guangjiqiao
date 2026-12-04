using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 手上的抽签筒：跟随手部锚点、始终保持竖直，摇动时签牌在筒里跳动，抽签时被抽中的那根升起。
    ///
    /// 为什么不直接把手柄旋转套上去：玩家的手腕姿态千变万化，硬跟会让筒子歪到天上去。
    /// 这里只把位置贴到手上，朝向始终朝世界正上方（偏航跟手），拿在手里的观感更稳定。
    /// </summary>
    [DisallowMultipleComponent]
    public class HeldLotTube : MonoBehaviour
    {
        [Header("挂点")]
        [Tooltip("手部锚点（运行时由流程脚本塞进来）")]
        [SerializeField] Transform holdAnchor;
        [Tooltip("相对手部的世界空间偏移：筒子底部（轴点）要略低于手心，握着才自然")]
        [SerializeField] Vector3 worldOffset = new Vector3(0f, -0.08f, 0.02f);
        [SerializeField] float followSharpness = 16f;

        [Header("签牌")]
        [Tooltip("筒里的签牌，顺序要与抽签结果枚举一致（上上/上/中）")]
        [SerializeField] Transform[] sticks;
        [Tooltip("摇动时的最大摆动角度（度）")]
        [SerializeField] float rattleAngle = 8f;
        [Tooltip("摇动时的竖直跳动幅度（米）")]
        [SerializeField] float rattleHop = 0.008f;
        [SerializeField] float rattleSharpness = 12f;
        [Tooltip("被抽中的签升起的高度（米）")]
        [SerializeField] float drawRise = 0.12f;
        [SerializeField] float drawSpeed = 0.9f;

        Vector3[] stickBasePos;
        Quaternion[] stickBaseRot;
        float rattle;           // 0..1 摇动强度（目标）
        float rattleNow;        // 0..1 平滑后的摇动强度
        int drawnIndex = -1;
        float drawProgress;     // 0..1 抽签升起进度
        bool visible;

        void Awake()
        {
            CacheSticks();
            SetVisible(false, true);
        }

        void CacheSticks()
        {
            if (sticks == null) return;
            stickBasePos = new Vector3[sticks.Length];
            stickBaseRot = new Quaternion[sticks.Length];
            for (int i = 0; i < sticks.Length; i++)
            {
                if (sticks[i] == null) continue;
                stickBasePos[i] = sticks[i].localPosition;
                stickBaseRot[i] = sticks[i].localRotation;
            }
        }

        public void Follow(Transform anchor)
        {
            holdAnchor = anchor;
        }

        public void SetVisible(bool on, bool instant = false)
        {
            visible = on;
            foreach (var r in GetComponentsInChildren<Renderer>(true))
                r.enabled = on;
            foreach (var c in GetComponentsInChildren<Collider>(true))
                c.enabled = false;          // 筒/签都不参与射线，避免挡住摊位的点击
            if (!on)
            {
                rattle = 0f;
                rattleNow = 0f;
                drawnIndex = -1;
                drawProgress = 0f;
                RestoreSticks();
            }
            if (on && instant) { }
        }

        public bool IsVisible => visible;

        /// <summary>开始 / 停止摇动动画。</summary>
        public void SetRattling(bool on) => rattle = on ? 1f : 0f;

        /// <summary>抽签结果：让第 index 根签从筒里升起。</summary>
        public void DrawStick(int index)
        {
            if (sticks == null || sticks.Length == 0) return;
            drawnIndex = Mathf.Clamp(index, 0, sticks.Length - 1);
            drawProgress = 0f;
        }

        public void ResetRitual()
        {
            drawnIndex = -1;
            drawProgress = 0f;
            rattle = rattleNow = 0f;
            RestoreSticks();
        }

        void RestoreSticks()
        {
            if (sticks == null || stickBasePos == null) return;
            for (int i = 0; i < sticks.Length; i++)
            {
                if (sticks[i] == null) continue;
                sticks[i].localPosition = stickBasePos[i];
                sticks[i].localRotation = stickBaseRot[i];
            }
        }

        void LateUpdate()
        {
            if (!visible) return;

            if (holdAnchor != null)
            {
                Vector3 targetPos = holdAnchor.position + worldOffset;
                float k = 1f - Mathf.Exp(-followSharpness * Time.deltaTime);
                transform.position = Vector3.Lerp(transform.position, targetPos, k);

                // 偏航跟手，俯仰/滚转锁死在世界竖直方向
                Vector3 flat = holdAnchor.forward;
                flat.y = 0f;
                if (flat.sqrMagnitude < 0.0004f) flat = transform.forward;
                flat.y = 0f;
                Quaternion targetRot = Quaternion.LookRotation(flat.normalized, Vector3.up);
                transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, k);
            }
            else
            {
                transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.identity, 1f - Mathf.Exp(-followSharpness * Time.deltaTime));
            }

            AnimateSticks();
        }

        void AnimateSticks()
        {
            if (sticks == null || stickBasePos == null) return;

            rattleNow = Mathf.MoveTowards(rattleNow, rattle, Time.deltaTime * rattleSharpness);
            drawProgress = Mathf.MoveTowards(drawProgress, drawnIndex >= 0 ? 1f : 0f, Time.deltaTime * drawSpeed);

            float t = Time.time;
            for (int i = 0; i < sticks.Length; i++)
            {
                var s = sticks[i];
                if (s == null) continue;

                // 每根签用不同相位，看起来才像散在筒里乱撞
                float phase = i * 2.1f;
                float x = (Mathf.PerlinNoise(t * 9f + phase, 0f) - 0.5f) * 2f;
                float z = (Mathf.PerlinNoise(0f, t * 9f + phase) - 0.5f) * 2f;

                Quaternion rattleRot = Quaternion.Euler(x * rattleAngle * rattleNow, 0f, z * rattleAngle * rattleNow);
                Vector3 hop = Vector3.up * (Mathf.Abs(x) * rattleHop * rattleNow);

                Vector3 pos = stickBasePos[i] + hop;
                Quaternion rot = stickBaseRot[i] * rattleRot;

                // 抽中的那根：升起并朝观者方向倾一点，让签面更容易被看到
                if (i == drawnIndex && drawProgress > 0f)
                {
                    float e = Mathf.SmoothStep(0f, 1f, drawProgress);
                    pos += Vector3.up * (drawRise * e);
                    rot = Quaternion.Slerp(rot, Quaternion.Euler(-8f, 0f, 0f) * stickBaseRot[i], e);
                }

                s.localPosition = pos;
                s.localRotation = rot;
            }
        }
    }
}
