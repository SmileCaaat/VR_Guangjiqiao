using UnityEngine;

namespace CustomXR
{
    /// <summary>
    /// 固定 VR 出生点眼高。
    ///
    /// 背景：XR 设备上报的头部高度会叠加在 Camera Offset 上，导致不同身高（或坐着/站着）
    /// 的玩家进入场景时眼高不同，进而产生眩晕与比例判断偏差。
    ///
    /// 原理：每帧反算 Camera Offset 的 Y，使「相机相对 XR Origin 根节点的 Y」
    /// 恒等于 eyeHeightAboveOrigin。相机自身的 localPosition 完全不动（仍由
    /// TrackedPoseDriver 驱动），因此立体渲染、转头都不受影响，只锁定垂直高度。
    ///
    /// 未检测到有效头部姿态时（编辑器未连头显、TrackedPoseDriver 尚未上报），
    /// 自动退回 fallbackCameraYOffset，保持编辑器预览正常。
    /// </summary>
    [DefaultExecutionOrder(20000)]   // 必须晚于 XROrigin 与 TrackedPoseDriver
    [DisallowMultipleComponent]
    public class FixedEyeHeight : MonoBehaviour
    {
        [Header("引用（留空则自动查找子层级）")]
        [SerializeField] private Transform cameraTransform;
        [SerializeField] private Transform cameraOffset;

        [Header("固定眼高（相机相对 XR Origin 原点的 Y，单位：米）")]
        [Tooltip("玩家眼睛离 XR Origin 原点的高度。调大=视野更高，调小=更矮。所有玩家一律相同。")]
        [SerializeField] private float eyeHeightAboveOrigin = 1.65f;

        [Header("无头部姿态时的兜底高度")]
        [Tooltip("编辑器未连头显 / 设备尚未上报姿态时，Camera Offset 使用的 Y 值（等于 XROrigin 的 Camera Y Offset）。")]
        [SerializeField] private float fallbackCameraYOffset = 1.65f;

        [Header("选项")]
        [Tooltip("允许真实下蹲时眼高跟随下降的最大量（米）。0 = 完全锁死，蹲下视野不变。")]
        [SerializeField] private float allowedCrouchDrop = 0.0f;

        [Tooltip("开启后每 2 秒在 Console 打印一次实际眼高，用于验证锁定是否生效。")]
        [SerializeField] private bool logDiagnostics = false;

        private bool _deviceSeen;
        private bool _baselineCaptured;
        private float _deviceBaselineY;
        private float _logTimer;

        /// <summary>目标眼高（相对 Origin）。运行时改这个值会立即生效。</summary>
        public float EyeHeightAboveOrigin
        {
            get { return eyeHeightAboveOrigin; }
            set { eyeHeightAboveOrigin = value; }
        }

        /// <summary>当前实际眼高（相对 Origin），调试用。</summary>
        public float CurrentEyeHeightAboveOrigin
        {
            get
            {
                if (cameraTransform == null || cameraOffset == null) return float.NaN;
                return cameraOffset.localPosition.y + cameraTransform.localPosition.y;
            }
        }

        private void Reset()
        {
            ResolveReferences();
        }

        private void Awake()
        {
            ResolveReferences();
        }

        private void Start()
        {
            ApplyEyeHeight();
        }

        private void OnEnable()
        {
            Application.onBeforeRender += ApplyEyeHeight;
        }

        private void OnDisable()
        {
            Application.onBeforeRender -= ApplyEyeHeight;
        }

        private void LateUpdate()
        {
            ApplyEyeHeight();

            if (logDiagnostics)
            {
                _logTimer += Time.unscaledDeltaTime;
                if (_logTimer >= 2f)
                {
                    _logTimer = 0f;
                    Debug.Log(string.Format(
                        "[FixedEyeHeight] 目标={0:F3}m 实际={1:F3}m 设备头高={2:F3}m OffsetY={3:F3}m",
                        eyeHeightAboveOrigin, CurrentEyeHeightAboveOrigin,
                        cameraTransform != null ? cameraTransform.localPosition.y : 0f,
                        cameraOffset != null ? cameraOffset.localPosition.y : 0f));
                }
            }
        }

        /// <summary>把 Camera Offset 的 Y 反算到目标值。可重复调用（幂等）。</summary>
        public void ApplyEyeHeight()
        {
            if (cameraTransform == null || cameraOffset == null) return;

            float deviceY = cameraTransform.localPosition.y;
            if (deviceY > 0.02f) _deviceSeen = true;   // 一旦收到过有效姿态就永久接管

            float targetOffsetY;

            if (!_deviceSeen)
            {
                // 无有效头部姿态：交给 XROrigin 的 Camera Y Offset 兜底，保持编辑器预览正常
                targetOffsetY = fallbackCameraYOffset;
            }
            else
            {
                float effectiveHeight = eyeHeightAboveOrigin;

                // 可选：允许下蹲跟随（默认关闭）
                if (allowedCrouchDrop > 0f)
                {
                    if (!_baselineCaptured)
                    {
                        _deviceBaselineY = deviceY;
                        _baselineCaptured = true;
                    }
                    float drop = Mathf.Clamp(_deviceBaselineY - deviceY, 0f, allowedCrouchDrop);
                    effectiveHeight -= drop;
                }

                targetOffsetY = effectiveHeight - deviceY;
            }

            Vector3 lp = cameraOffset.localPosition;
            if (Mathf.Abs(lp.y - targetOffsetY) > 0.0002f)
            {
                lp.y = targetOffsetY;
                cameraOffset.localPosition = lp;
            }
        }

        private void ResolveReferences()
        {
            if (cameraTransform == null)
            {
                Camera cam = GetComponentInChildren<Camera>(true);
                if (cam != null) cameraTransform = cam.transform;
            }

            if (cameraOffset == null && cameraTransform != null)
            {
                Transform p = cameraTransform.parent;
                if (p != null) cameraOffset = p;
            }

            if (cameraTransform == null || cameraOffset == null)
            {
                Debug.LogWarning("[FixedEyeHeight] 未能自动找到 Main Camera / Camera Offset，请在 Inspector 手动指定。");
            }
        }

        [ContextMenu("打印当前眼高")]
        private void LogEyeHeight()
        {
            Debug.Log(string.Format("[FixedEyeHeight] 目标={0:F3}m 实际={1:F3}m 设备已接入={2}",
                eyeHeightAboveOrigin, CurrentEyeHeightAboveOrigin, _deviceSeen));
        }
    }
}
