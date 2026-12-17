using System.Collections;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.Video;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 结尾的祠堂放映厅：黑场里把玩家传送到座位，渐亮后循环放片。
    ///
    /// 画面走 RenderTexture + 幕布 Quad，不用 <see cref="VideoRenderMode.CameraNearPlane"/> ——
    /// 立体渲染（SinglePassInstanced）下 NearPlane 模式经常只出一只眼，这坑浮桥 CG 那片已经踩过。
    ///
    /// 片源放在 StreamingAssets/video/ 下，按 url 播，不导入成 VideoClip：
    /// 一是换片子不用重新导入，二是避免 Unity 转码把 1080p 片子撑成几百 MB。
    ///
    /// 片源必须是 H.264。HEVC/H.265 在 Windows 编辑器要靠系统解码扩展、在 PICO 上要靠硬解，
    /// 不保证能放 —— 入工程前统一转成 H.264 High@4.0 + AAC。
    /// </summary>
    [DisallowMultipleComponent]
    public class CinemaFlow : MonoBehaviour
    {
        [Header("引用")]
        [Tooltip("留空自动找 XR Origin (XR Rig)")]
        [SerializeField] Transform rig;
        [Tooltip("玩家落点：位置取 y 当地面高度，朝向取 yaw 决定面向哪块幕布")]
        [SerializeField] Transform seatPoint;
        [Tooltip("幕布 Renderer（Quad）")]
        [SerializeField] Renderer screenRenderer;
        [Tooltip("留空自动取本物体上的 VideoPlayer")]
        [SerializeField] VideoPlayer video;
        [Tooltip("声音输出；留空自动加一个 2D AudioSource")]
        [SerializeField] AudioSource audioOut;
        [Tooltip("进场时把河水/商贩环境音压下去，留空自动找场景里的 AmbientAudio")]
        [SerializeField] AmbientAudioDirector ambient;

        [Header("片源")]
        [Tooltip("StreamingAssets/video/ 下的文件名，含扩展名")]
        [SerializeField] string videoFileName = "Guangjiqiao_Cinema.mp4";
        [Tooltip("循环播放。片长 83.8 s，转场不打断就一直放")]
        [SerializeField] bool loop = true;

        [Header("音量")]
        [Tooltip("相对原片的衰减（dB）。0 = 原音量，-6 约等于一半")]
        [SerializeField] float volumeDb = 0f;

        [Header("节奏")]
        [Tooltip("从全黑渐亮到画面的时长")]
        [SerializeField] float fadeInDuration = 1.5f;
        [Tooltip("传送到座位后先在全黑里等多久，让追踪和画面稳定下来")]
        [SerializeField] float teleportSettle = 0.5f;
        [Tooltip("等解码开始的上限。1080p 首帧解码要 2~5 s，给短了会被误判成已播完")]
        [SerializeField] float playStartTimeout = 15f;

        [Header("环境音压制")]
        [Tooltip("进场后环境音缩到原来的多少倍")]
        [SerializeField] float ambientScaleInCinema = 0.12f;
        [Tooltip("进场后脚步声音量")]
        [SerializeField] float footstepVolumeInCinema = 0.25f;

        [Header("手柄操作")]
        [Tooltip("退出放映：黑场 → 停片 → 把玩家送回进厅前站的位置")]
        [SerializeField]
        string[] exitBindings =
        {
            "<XRController>{RightHand}/secondaryButton",
            "<XRController>{LeftHand}/secondaryButton",
            "<Keyboard>/escape",
        };

        [Tooltip("再看一遍：从头重新播")]
        [SerializeField]
        string[] replayBindings =
        {
            "<XRController>{RightHand}/primaryButton",
            "<XRController>{LeftHand}/primaryButton",
            "<Keyboard>/r",
        };

        [Header("刚才走的节奏")]
        [Tooltip("退出时压到全黑的时长")]
        [SerializeField] float exitFadeOut = 0.8f;
        [Tooltip("送回原位后渐亮的时长")]
        [SerializeField] float exitFadeIn = 1.2f;
        [Tooltip("重看时压黑的时长（比退出短，别让人觉得卡住）")]
        [SerializeField] float replayFadeOut = 0.4f;

        [Header("按键提示")]
        [Tooltip("挂在相机下的提示牌根物体，需要带 CanvasGroup。留空则不出提示")]
        [SerializeField] CanvasGroup hintGroup;
        [Tooltip("进厅后提示亮多久再淡出（秒）")]
        [SerializeField] float hintDuration = 12f;
        [Tooltip("提示淡入 / 淡出时长")]
        [SerializeField] float hintFade = 0.8f;

        [Header("事件")]
        [Tooltip("玩家退出放映、回到桥上之后触发")]
        public UnityEvent onExit;

        VideoPlayer vp;
        AudioSource audioSrc;
        RenderTexture rt;
        Renderer fadeQuad;
        Material fadeMat;
        Shader fadeShader;
        InputAction exitAction;
        InputAction replayAction;
        bool exitRequested;
        bool replayRequested;
        bool running;
        float fade = 1f;

        // 进厅前玩家站哪儿 —— 退出时原路送回，不在场景里再放一个返回点
        Vector3 homePos;
        Quaternion homeRot;
        bool hasHome;

        public bool IsRunning => running;
        public float Volume => Mathf.Pow(10f, volumeDb / 20f);

        void Awake()
        {
            ResolveRefs();
            BuildActions();
        }

        void ResolveRefs()
        {
            if (video == null) video = GetComponent<VideoPlayer>();
            vp = video;

            if (audioOut == null)
            {
                audioOut = GetComponent<AudioSource>();
                if (audioOut == null) audioOut = gameObject.AddComponent<AudioSource>();
            }
            audioOut.playOnAwake = false;
            audioOut.spatialBlend = 0f;
            audioOut.dopplerLevel = 0f;
            audioOut.volume = Volume;

            if (rig == null)
            {
                var xr = FindByName("XR Origin (XR Rig)");
                if (xr != null) rig = xr;
            }

            if (ambient == null) ambient = FindFirst<AmbientAudioDirector>();
        }

        static Transform FindByName(string name)
        {
            foreach (var t in FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (t.name == name) return t;
            return null;
        }

        static T FindFirst<T>() where T : Object
        {
            var all = FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            return all.Length > 0 ? all[0] : null;
        }

        // ---------------------------------------------------------------- 手柄

        void BuildActions()
        {
            exitAction = MakeButton("CinemaExit", exitBindings, () => exitRequested = true);
            replayAction = MakeButton("CinemaReplay", replayBindings, () => replayRequested = true);
        }

        static InputAction MakeButton(string name, string[] bindings, System.Action onPressed)
        {
            var a = new InputAction(name, InputActionType.Button);
            if (bindings != null)
                foreach (var b in bindings)
                    if (!string.IsNullOrWhiteSpace(b)) a.AddBinding(b);
            a.performed += _ => onPressed();
            // 先不启用：只有放映中才接收，免得平时在桥上按 A / B 攒下一堆请求
            return a;
        }

        void SetActionsEnabled(bool on)
        {
            if (exitAction != null)
            {
                if (on && !exitAction.enabled) exitAction.Enable();
                else if (!on && exitAction.enabled) exitAction.Disable();
            }
            if (replayAction != null)
            {
                if (on && !replayAction.enabled) replayAction.Enable();
                else if (!on && replayAction.enabled) replayAction.Disable();
            }
        }

        /// <summary>把「进厅前的站位」记下来，退出时原样送回。</summary>
        void CaptureHome()
        {
            if (rig == null) { hasHome = false; return; }
            homePos = rig.position;
            homeRot = rig.rotation;
            hasHome = true;
        }

        // ---------------------------------------------------------------- 提示牌

        Coroutine hintCo;

        void ShowHint()
        {
            if (hintGroup == null) return;
            if (hintCo != null) StopCoroutine(hintCo);
            hintCo = StartCoroutine(HintRoutine());
        }

        /// <summary>
        /// 提示牌只亮前十几秒：牌子跟着头走会挡视线，常驻反而烦。
        /// 用 realtime 计时，暂停/慢放不影响它按时退场。
        /// </summary>
        IEnumerator HintRoutine()
        {
            var go = hintGroup.gameObject;
            go.SetActive(true);
            hintGroup.alpha = 0f;

            for (float t = 0f; t < hintFade; t += Time.unscaledDeltaTime)
            {
                hintGroup.alpha = Mathf.Clamp01(t / hintFade);
                yield return null;
            }
            hintGroup.alpha = 1f;

            yield return new WaitForSecondsRealtime(hintDuration);

            for (float t = 0f; t < hintFade; t += Time.unscaledDeltaTime)
            {
                hintGroup.alpha = 1f - Mathf.Clamp01(t / hintFade);
                yield return null;
            }

            hintGroup.alpha = 0f;
            go.SetActive(false);
            hintCo = null;
        }

        void HideHint()
        {
            if (hintCo != null) { StopCoroutine(hintCo); hintCo = null; }
            if (hintGroup == null) return;
            hintGroup.alpha = 0f;
            hintGroup.gameObject.SetActive(false);
        }

        // ---------------------------------------------------------------- 对外

        /// <summary>开始整段影院流程。重复调用无副作用。</summary>
        public void Begin()
        {
            if (running) return;
            exitRequested = false;
            replayRequested = false;
            StartCoroutine(Run());
        }

        /// <summary>停片并收起（流程被中断时调）。</summary>
        public void StopAndHide()
        {
            if (vp != null) vp.Stop();
            SetAudio(0f);
            SetActionsEnabled(false);
            HideHint();
            running = false;
            exitRequested = false;
            replayRequested = false;
            if (fadeQuad != null) fadeQuad.enabled = false;
            if (ambient != null)
            {
                ambient.SetAmbientVolumeScale(1f);
                ambient.SetFootstepVolume(1f);
            }
        }

        [ContextMenu("▶ 播放结尾影院")]
        void DebugPlay() { Begin(); }

        // ---------------------------------------------------------------- 主流程

        IEnumerator Run()
        {
            running = true;

            BuildRenderer();
            EnsureFadeScreen();
            SetFade(1f);                     // 一切从全黑开始

            CaptureHome();                   // 先记下站位，再传送 —— 退出时靠它回桥上
            SetActionsEnabled(true);

            if (ambient != null)
            {
                ambient.SetAmbientVolumeScale(ambientScaleInCinema);
                ambient.SetFootstepVolume(footstepVolumeInCinema);
            }

            TeleportToSeat();
            if (teleportSettle > 0f) yield return new WaitForSeconds(teleportSettle);

            // 在黑场里就先起播：解码耗时被遮住，渐亮时画面已经在跑
            StartVideo();

            yield return WaitForVideoStart();

            SetAudio(0f);                      // 声音跟画面一起渐入，别在黑场里先炸一下
            yield return FadeTo(0f, fadeInDuration, true);

            ShowHint();

            // 放映中的主循环：可随时退出 / 重看；非循环模式还要盯着播完
            float dur = vp != null ? (float)(vp.length > 0 ? vp.length : vp.clip != null ? vp.clip.length : 0f) : 0f;
            float elapsed = 0f;

            while (true)
            {
                if (exitRequested)
                {
                    exitRequested = false;
                    yield return ExitToHome();
                    yield break;
                }

                if (replayRequested)
                {
                    replayRequested = false;
                    yield return ReplayFromStart();
                    elapsed = 0f;
                    continue;
                }

                elapsed += Time.unscaledDeltaTime;

                if (!loop)
                {
                    // 起步 1.5 s 内 isPlaying 可能还是 false，别误判成播完
                    if (elapsed > 1.5f && vp != null && !vp.isPlaying) break;
                    if (elapsed > dur + 3f) break;
                }

                yield return null;
            }

            // 非循环：播完压回黑场收尾
            SetActionsEnabled(false);
            HideHint();
            yield return FadeTo(1f, 1.2f, true);
            if (vp != null) vp.Stop();
            SetAudio(0f);
            if (ambient != null)
            {
                ambient.SetAmbientVolumeScale(1f);
                ambient.SetFootstepVolume(1f);
            }
            running = false;
            if (fadeQuad != null) fadeQuad.enabled = false;
        }

        /// <summary>等解码起播（1080p 首帧要几秒）。</summary>
        IEnumerator WaitForVideoStart()
        {
            float wait = 0f;
            while (vp != null && !vp.isPlaying && wait < playStartTimeout)
            {
                wait += Time.unscaledDeltaTime;
                yield return null;
            }

            if (vp == null || !vp.isPlaying)
            {
                Debug.LogWarning("[CinemaFlow] " + playStartTimeout.ToString("F0")
                                 + " s 内没能开始播放，检查 StreamingAssets/video/" + videoFileName
                                 + " 是否存在且为 H.264 编码");
            }
        }

        // ---------------------------------------------------------------- 退出 / 回看

        /// <summary>黑场 → 停片 → 送回进厅前的位置 → 恢复环境音 → 渐亮。</summary>
        IEnumerator ExitToHome()
        {
            SetActionsEnabled(false);
            HideHint();

            yield return FadeTo(1f, exitFadeOut, true);

            if (vp != null) vp.Stop();
            SetAudio(0f);

            if (vp != null) vp.Stop();

            if (hasHome && rig != null)
            {
                rig.SetPositionAndRotation(homePos, homeRot);
            }
            else
            {
                Debug.LogWarning("[CinemaFlow] 没有记录到进厅前的站位，玩家留在座位上");
            }

            if (ambient != null)
            {
                ambient.SetAmbientVolumeScale(1f);
                ambient.SetFootstepVolume(1f);
            }

            // 传送后给追踪系统一两帧稳定，否则渐亮会先看到画面抖一下
            yield return new WaitForSecondsRealtime(0.15f);
            yield return FadeTo(0f, exitFadeIn);

            running = false;
            if (fadeQuad != null) fadeQuad.enabled = false;
            onExit?.Invoke();
            Debug.Log("[CinemaFlow] 已退出放映，玩家回到进厅前的位置");
        }

        /// <summary>压黑 → 从头重播 → 渐亮。座位不动，只重放片子。</summary>
        IEnumerator ReplayFromStart()
        {
            yield return FadeTo(1f, replayFadeOut, true);

            StartVideo();            // 内部先 Stop 再 Play，url 源会从第 0 帧重新解
            yield return WaitForVideoStart();

            SetAudio(0f);
            yield return FadeTo(0f, fadeInDuration, true);
        }

        void TeleportToSeat()
        {
            if (rig == null)
            {
                Debug.LogWarning("[CinemaFlow] 找不到 XR Rig，玩家没有被传送到座位");
                return;
            }
            if (seatPoint == null)
            {
                Debug.LogWarning("[CinemaFlow] 没有设置 seatPoint，玩家留在原地");
                return;
            }

            rig.position = seatPoint.position;
            rig.rotation = Quaternion.Euler(0f, seatPoint.eulerAngles.y, 0f);
        }

        // ---------------------------------------------------------------- 视频

        void BuildRenderer()
        {
            ResolveRefs();
            if (vp == null)
            {
                Debug.LogWarning("[CinemaFlow] 没有 VideoPlayer 组件");
                return;
            }

            int w = 1920, h = 1080;
            if (rt != null && rt.width == w && rt.height == h) { vp.targetTexture = rt; return; }
            if (rt != null) { rt.Release(); DestroyImmediate(rt); }

            rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32)
            {
                name = "Cinema_Screen_" + w + "x" + h,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            rt.Create();

            if (screenRenderer != null)
            {
                var mat = screenRenderer.sharedMaterial;
                if (mat == null)
                {
                    mat = new Material(ScreenShader()) { name = "M_Cinema_Screen" };
                    screenRenderer.sharedMaterial = mat;
                }
                mat.mainTexture = rt;
                if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", rt);
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
                if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", 0f);   // 双面，万一人绕到后面也不黑
            }
            else
            {
                Debug.LogWarning("[CinemaFlow] 没有指定幕布 Renderer，画面无处可贴");
            }
        }

        static Shader ScreenShader()
        {
            var s = Shader.Find("Universal Render Pipeline/Unlit");
            if (s == null) s = Shader.Find("Unlit/Texture");
            return s;
        }

        void StartVideo()
        {
            if (vp == null) return;

            string dir = System.IO.Path.Combine(Application.streamingAssetsPath, "video");
            string path = System.IO.Path.Combine(dir, videoFileName);

            vp.playOnAwake = false;
            vp.isLooping = loop;
            vp.waitForFirstFrame = true;
            vp.skipOnDrop = false;
            vp.source = VideoSource.Url;
            // Android / PICO 的 streamingAssetsPath 本身就是 jar:file:// 前缀，不能再加
            vp.url = Application.platform == RuntimePlatform.Android
                ? path
                : "file:///" + path.Replace("\\", "/");

            vp.renderMode = VideoRenderMode.RenderTexture;
            vp.targetTexture = rt;

            vp.audioOutputMode = VideoAudioOutputMode.AudioSource;
            vp.controlledAudioTrackCount = 1;
            vp.EnableAudioTrack(0, true);
            vp.SetTargetAudioSource(0, audioOut);
            audioOut.volume = Volume;

            vp.Stop();
            vp.Play();
        }

        void SetAudio(float k)
        {
            if (audioOut != null) audioOut.volume = Volume * Mathf.Clamp01(k);
        }

        // ---------------------------------------------------------------- 黑场遮罩

        /// <summary>
        /// 全屏黑遮罩直接挂相机下。
        /// 不套容器：实测（Unity 6.3 / URP / SinglePassInstanced）挂在「相机→空物体→面片」
        /// 两层结构下的面片完全不渲染，直接挂相机才可见。
        /// </summary>
        void EnsureFadeScreen()
        {
            if (fadeQuad != null) return;

            Camera cam = Camera.main;
            if (cam == null)
                foreach (var c in Camera.allCameras) if (c.isActiveAndEnabled) { cam = c; break; }
            if (cam == null) return;

            fadeShader = Shader.Find("Sprites/Default");
            if (fadeShader == null) fadeShader = Shader.Find("UI/Default");
            fadeMat = new Material(fadeShader) { name = "Cinema_Fade" };

            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = "Cinema_Fade";
            var col = go.GetComponent<Collider>();
            if (col != null) DestroyImmediate(col);

            go.transform.SetParent(cam.transform, false);
            go.transform.localPosition = new Vector3(0f, 0f, 0.35f);   // 近裁剪面里，别被裁掉
            go.transform.localRotation = Quaternion.identity;          // Quad 正面朝 −Z，相机朝 +Z 看正好

            // 稍微放大，覆盖整个视野（含单眼视差带来的边缘）
            go.transform.localScale = new Vector3(3.2f, 3.2f, 1f);

            fadeQuad = go.GetComponent<Renderer>();
            fadeQuad.sharedMaterial = fadeMat;
            fadeQuad.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            fadeQuad.receiveShadows = false;
            SetFade(1f);
        }

        void SetFade(float a)
        {
            fade = Mathf.Clamp01(a);
            if (fadeMat == null) return;

            // 线性空间下 alpha 混合看着不是线性的，按 2.2 反补一次，眼睛里才是匀速
            float aLin = 1f - Mathf.Pow(1f - fade, 2.2f);
            fadeMat.color = new Color(0f, 0f, 0f, aLin);
            if (fadeQuad != null) fadeQuad.enabled = fade > 0.001f;
        }

        IEnumerator FadeTo(float target, float dur, bool rampAudio = false)
        {
            float from = fade;
            if (dur <= 0f)
            {
                SetFade(target);
                if (rampAudio) SetAudio(target < 0.5f ? 1f : 0f);
                yield break;
            }

            float t = 0f;
            while (t < dur)
            {
                t += Time.unscaledDeltaTime;
                float u = Mathf.Clamp01(t / dur);
                u = u * u * (3f - 2f * u);
                SetFade(Mathf.Lerp(from, target, u));
                if (rampAudio) SetAudio(target < 0.5f ? u : 1f - u);
                yield return null;
            }
            SetFade(target);
            if (rampAudio) SetAudio(target < 0.5f ? 1f : 0f);
        }

        void OnDestroy()
        {
            exitAction?.Dispose();
            replayAction?.Dispose();
            if (rt != null) { rt.Release(); Destroy(rt); }
            if (fadeQuad != null) Destroy(fadeQuad.gameObject);
        }    }
}
