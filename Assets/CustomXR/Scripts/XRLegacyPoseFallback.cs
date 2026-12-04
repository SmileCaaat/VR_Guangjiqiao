using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR;

namespace CustomXR
{
    /// <summary>
    /// 手柄位姿兜底驱动。
    ///
    /// 背景：在 PC 串流（PICO Connect / SteamVR）的 OpenXR 链路上，按钮类 Action 正常，
    /// 但 InputSystem 侧的手柄位姿（devicePosition / deviceRotation）没有真正送达，
    /// TrackedPoseDriver 拿到的是零位姿，手柄会固定贴在原点。
    /// 同一条链路上 legacy XR 接口（UnityEngine.XR.InputDevices）却能拿到有效位姿。
    ///
    /// 该组件的策略：
    /// - 当 TrackedPoseDriver 的 Tracking State 动作报告“已追踪”时，完全让位，什么都不做；
    /// - 当它报告“未追踪”时，暂时关闭 TrackedPoseDriver（否则它每帧会把零位姿写回 Transform），
    ///   改用 legacy XR 设备位姿驱动控制器节点；
    /// - 位姿恢复后自动把 TrackedPoseDriver 打开，回到原生链路。
    ///
    /// 因此在 PICO 真机（PXR_Loader）等原生位姿正常的平台上，该组件是惰性的。
    /// </summary>
    [DisallowMultipleComponent]
    public class XRLegacyPoseFallback : MonoBehaviour
    {
        [System.Serializable]
        public class HandBinding
        {
            [Tooltip("仅用于 Inspector 辨识")]
            public string label = "Left";

            [Tooltip("手别特征，用于匹配 legacy XR 设备")]
            public InputDeviceCharacteristics hand = InputDeviceCharacteristics.Left;

            [Tooltip("要驱动的控制器根节点")]
            public Transform target;

            [Tooltip("同节点的 TrackedPoseDriver，用于探测原生位姿是否生效")]
            public TrackedPoseDriver driver;
        }

        [Tooltip("需要兜底的手柄列表")]
        public List<HandBinding> hands = new List<HandBinding>();

        [Tooltip("打开后首次接管时输出日志（仅调试用）")]
        public bool logWhenActive;

        readonly List<InputDevice> _devices = new List<InputDevice>();
        readonly HashSet<int> _logged = new HashSet<int>();
        readonly List<bool> _driving = new List<bool>();

        void OnEnable()
        {
            Application.onBeforeRender += ApplyPoses;
            SyncDrivingList();
        }

        void OnDisable()
        {
            Application.onBeforeRender -= ApplyPoses;
            _logged.Clear();
            _driving.Clear();
        }

        void Update()
        {
            ApplyPoses();
        }

        void SyncDrivingList()
        {
            _driving.Clear();
            for (int i = 0; i < hands.Count; i++)
                _driving.Add(false);
        }

        void ApplyPoses()
        {
            if (hands.Count == 0)
                return;

            if (_driving.Count != hands.Count)
                SyncDrivingList();

            for (int i = 0; i < hands.Count; i++)
            {
                var binding = hands[i];
                if (binding == null || binding.target == null)
                    continue;

                if (HasUsableNativePose(binding))
                {
                    // 原生位姿可用：恢复 TrackedPoseDriver，自己不再插手
                    if (binding.driver != null && !binding.driver.enabled)
                        binding.driver.enabled = true;

                    _driving[i] = false;
                    continue;
                }

                // 原生位姿不可用：关掉 TrackedPoseDriver，避免零位姿覆盖
                if (binding.driver != null && binding.driver.enabled)
                    binding.driver.enabled = false;

                if (!TryGetLegacyPose(binding.hand, out var position, out var rotation))
                    continue;

                binding.target.localPosition = position;
                binding.target.localRotation = rotation;

                if (!_driving[i] && logWhenActive && _logged.Add(i))
                    Debug.Log("[XRLegacyPoseFallback] " + binding.label + " 已切换到 legacy XR 位姿驱动");

                _driving[i] = true;
            }
        }

        /// <summary>
        /// 判断 TrackedPoseDriver 这条链路是否真的能给出可用位姿。
        /// 注意：串流链路上出现过“Tracking State 报已追踪、但位置值恒为 0”的情况，
        /// 所以这里必须校验位置值，不能只看追踪状态。
        /// </summary>
        static bool HasUsableNativePose(HandBinding binding)
        {
            var driver = binding.driver;
            if (driver == null)
                return false;

            // 忽略追踪状态时 TrackedPoseDriver 会无条件套用位姿
            if (driver.ignoreTrackingState)
                return true;

            var positionAction = driver.positionInput.action;
            if (positionAction != null && positionAction.enabled)
            {
                if (positionAction.ReadValue<Vector3>().sqrMagnitude > 1e-6f)
                    return true;
            }

            var rotationAction = driver.rotationInput.action;
            if (rotationAction != null && rotationAction.enabled)
            {
                var q = rotationAction.ReadValue<Quaternion>();
                // 未写入的动作会读到 (0,0,0,0)，它不是合法旋转，必须先用模长排除
                bool isNormalized = Mathf.Abs(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w - 1f) < 1e-3f;
                if (isNormalized && Mathf.Abs(Quaternion.Dot(q, Quaternion.identity)) < 1f - 1e-5f)
                    return true;
            }

            return false;
        }

        bool TryGetLegacyPose(InputDeviceCharacteristics hand, out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;

            _devices.Clear();
            InputDevices.GetDevicesWithCharacteristics(InputDeviceCharacteristics.Controller | hand, _devices);

            for (int i = 0; i < _devices.Count; i++)
            {
                var device = _devices[i];
                if (!device.isValid)
                    continue;

                if (device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) && !tracked)
                    continue;

                if (!device.TryGetFeatureValue(CommonUsages.devicePosition, out position))
                    continue;

                if (!device.TryGetFeatureValue(CommonUsages.deviceRotation, out rotation))
                    continue;

                return true;
            }

            return false;
        }
    }
}
