using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace CustomXR
{
    /// <summary>
    /// 全场共享的一块 World Space 信息面板：由 <see cref="XRItemInfo"/> 驱动，
    /// 出现在被选中道具的前方，始终朝向使用者，松开后延迟淡出。
    /// </summary>
    [DisallowMultipleComponent]
    public class XRInfoPanel : MonoBehaviour
    {
        public static XRInfoPanel Instance { get; private set; }

        [Header("面板引用")]
        [SerializeField] private Canvas canvas;
        [SerializeField] private CanvasGroup group;
        [SerializeField] private Text titleText;
        [SerializeField] private Text bodyText;

        [Header("位置")]
        [Tooltip("留空则使用 Camera.main")]
        [SerializeField] private Camera targetCamera;

        [Tooltip("面板与道具表面之间保持的间距（米）")]
        [SerializeField] private float surfaceGap = 0.34f;

        [Tooltip("面板中心离地高度的下限（米）")]
        [SerializeField] private float minHeight = 1.02f;

        [Tooltip("面板中心离地高度的上限（米）")]
        [SerializeField] private float maxHeight = 1.78f;

        [Tooltip("超过这个距离自动收起（米）")]
        [SerializeField] private float maxDistance = 4.5f;

        [Header("动画")]
        [SerializeField] private float followLerp = 9f;
        [SerializeField] private float fadeSpeed = 14f;

        [Tooltip("松开后延迟多久收起（秒）")]
        [SerializeField] private float hideDelay = 1.8f;

        private Transform _anchor;
        private float _radius = 0.25f;
        private float _hideAt;
        private float _alpha;
        private bool _snapToTarget;
        private XRItemInfo _current;

        private static Font _cjkFont;
        private static bool _cjkFontResolved;

        public bool IsShowing => _current != null && Time.unscaledTime < _hideAt;
        public XRItemInfo Current => _current;

        private void Awake()
        {
            Instance = this;
            EnsureReadableFont();
            _alpha = 0f;
            if (group != null)
                group.alpha = 0f;
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
        }

        // ---------------- 对外接口 ----------------

        /// <summary>显示某个道具的信息面板。</summary>
        public void Show(XRItemInfo info)
        {
            if (info == null)
                return;

            _current = info;
            _anchor = info.transform;
            _radius = info.Radius;

            if (titleText != null)
                titleText.text = info.Title;

            if (bodyText != null)
                bodyText.text = info.BuildBody();

            _hideAt = float.PositiveInfinity;
            _snapToTarget = true;

            if (canvas != null)
                canvas.enabled = true;
        }

        /// <summary>松开 / 离开后延迟收起；只在收起当前道具时才生效。</summary>
        public void NotifyReleased(XRItemInfo info)
        {
            if (info == null || _current != info)
                return;

            _hideAt = Mathf.Min(_hideAt, Time.unscaledTime + hideDelay);
        }

        /// <summary>立即收起。</summary>
        public void HideImmediate()
        {
            _hideAt = 0f;
            _current = null;
        }

        // ---------------- 每帧摆放 ----------------

        private void LateUpdate()
        {
            var cam = ResolveCamera();
            if (cam == null)
                return;

            var visible = _current != null && Time.unscaledTime < _hideAt;

            if (visible && _anchor != null)
            {
                var camPos = cam.transform.position;
                var anchorPos = _anchor.position;

                if ((anchorPos - camPos).sqrMagnitude > maxDistance * maxDistance)
                    visible = false;
            }
            else if (_anchor == null)
            {
                visible = false;
            }

            if (visible && _anchor != null)
                PlacePanel(cam.transform);

            _alpha = Mathf.MoveTowards(_alpha, visible ? 1f : 0f, fadeSpeed * Time.unscaledDeltaTime);
            if (group != null)
                group.alpha = _alpha;

            if (!visible && _alpha <= 0.001f)
                _current = null;
        }

        private void PlacePanel(Transform camTransform)
        {
            var camPos = camTransform.position;
            var anchorPos = _anchor.position;

            // 从道具指向使用者的水平方向，面板摆在道具与使用者之间
            var toUser = camPos - anchorPos;
            toUser.y = 0f;
            if (toUser.sqrMagnitude < 0.0004f)
                toUser = camTransform.forward;
            toUser.Normalize();

            var targetPos = anchorPos + toUser * (_radius + surfaceGap);
            targetPos.y = Mathf.Clamp(anchorPos.y + 0.1f, minHeight, maxHeight);

            if (_snapToTarget)
            {
                transform.position = targetPos;
                _snapToTarget = false;
            }
            else
            {
                var t = 1f - Mathf.Exp(-followLerp * Time.unscaledDeltaTime);
                transform.position = Vector3.Lerp(transform.position, targetPos, t);
            }

            // World Space 画布正面朝向摄像机：forward 指向远离使用者的方向
            var facing = transform.position - camPos;
            if (facing.sqrMagnitude < 0.0001f)
                facing = camTransform.forward;

            var targetRot = Quaternion.LookRotation(facing, Vector3.up);
            transform.rotation = _snapToTarget
                ? targetRot
                : Quaternion.Slerp(transform.rotation, targetRot, 1f - Mathf.Exp(-followLerp * Time.unscaledDeltaTime));
        }

        private Camera ResolveCamera()
        {
            if (targetCamera != null)
                return targetCamera;

            targetCamera = Camera.main;
            return targetCamera;
        }

        // ---------------- 中文字体 ----------------

        /// <summary>
        /// 内置字体在部分平台缺少中文字形，运行时优先换成系统 CJK 字体；换不到就保持内置字体。
        /// </summary>
        private void EnsureReadableFont()
        {
            var font = ResolveCjkFont();
            if (font == null)
                return;

            if (titleText != null)
                titleText.font = font;
            if (bodyText != null)
                bodyText.font = font;
        }

        private static Font ResolveCjkFont()
        {
            if (_cjkFontResolved)
                return _cjkFont;

            _cjkFontResolved = true;

            var candidates = new List<string>
            {
                "Microsoft YaHei UI",
                "Microsoft YaHei",
                "PingFang SC",
                "Noto Sans CJK SC",
                "Noto Sans SC",
                "Source Han Sans CN",
                "Droid Sans Fallback",
                "SimHei"
            };

            try
            {
                var font = Font.CreateDynamicFontFromOSFont(candidates.ToArray(), 24);
                if (font != null && font.HasCharacter('手'))
                {
                    _cjkFont = font;
                    return _cjkFont;
                }
            }
            catch
            {
                // 忽略：退回内置字体
            }

            _cjkFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            return _cjkFont;
        }
    }
}
