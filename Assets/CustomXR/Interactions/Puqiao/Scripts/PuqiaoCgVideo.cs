using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Video;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 浮桥开桥的 AIGC 影片播放器（占位 / 可替换）。
    ///
    /// 用法：换片子只要把 <see cref="clip"/> 指向新的 VideoClip，别的都不用动 ——
    /// 音量衰减、黑场渐入渐出、屏幕尺寸都按片段自己的宽高现算。
    ///
    /// 画面做法：把影片渲到 RenderTexture，再贴到一块**挂在相机下**的面片上（正对镜头、跟着头动）。
    /// 不用 CameraNearPlane 那种渲染模式，是因为立体渲染（SinglePassInstanced）下它经常只出一只眼。
    /// 面片后面还垫一块更大的黑底，这样画面外围不会漏出场景，渐入渐出也不会看见世界在闪。
    ///
    /// 音量：<see cref="volumeDb"/> 是相对原片的衰减，-15 = ×0.178。在运行时乘上去，
    /// 不做进导入设置 —— 换片子时无需重新配置，也不会因为重新导入而被冲掉。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(VideoPlayer))]
    public class PuqiaoCgVideo : MonoBehaviour
    {
        [Header("片源")]
        [Tooltip("要播的影片。换 AIGC 成片时只替换这个引用即可")]
        [SerializeField] VideoClip clip;
        [Tooltip("留空取本物体上的 VideoPlayer")]
        [SerializeField] VideoPlayer video;
        [Tooltip("声音输出用的 AudioSource；留空自动加一个（不走 3D 衰减）")]
        [SerializeField] AudioSource audioOut;

        [Header("音量")]
        [Tooltip("静音原片音轨。开桥这段改由船夫的 CF_4~7 现场讲解配音时勾上")]
        [SerializeField] bool mute = false;
        [Tooltip("相对原片的音量衰减（dB）。-15 即乘 0.178。负值变小，正值变大，0 = 原音量")]
        [SerializeField] float volumeDb = -15f;

        [Header("渐入渐出")]
        [SerializeField] bool fade = true;
        [Tooltip("从黑场淡入到画面的时长（秒）")]
        [SerializeField] float fadeIn = 0.8f;
        [Tooltip("淡出到黑场的时长（秒）；按影片剩余时间提前开始")]
        [SerializeField] float fadeOut = 0.8f;

        [Header("画面")]
        [Tooltip("自动建一块面向相机的屏幕面片（VR 里最稳）。关掉则只输出到下面的 Renderer")]
        [SerializeField] bool autoScreen = true;
        [Tooltip("autoScreen 关掉时，影片贴到这个 Renderer 上")]
        [SerializeField] Renderer targetRenderer;
        [Tooltip("面片离相机多远（米）。太近会顶到近裁剪面")]
        [SerializeField] float screenDistance = 2f;
        [Tooltip("画面占视野的比例，1 = 铺满，0.95 留一圈黑边")]
        [SerializeField] float screenFill = 0.94f;
        [Tooltip("面片后面垫一块黑底，挡住场景（影院感）。关掉会看见画面周围是真实场景")]
        [SerializeField] bool blackBackdrop = true;
        [Tooltip("用哪台相机做屏幕。留空取 Camera.main")]
        [SerializeField] Camera targetCamera;

        [Header("节奏")]
        [Tooltip("等影片开始播放的上限（秒）。首次解码常要好几秒，给短了会被误判成\"已播完\"")]
        [SerializeField] float playStartTimeout = 10f;
        [Tooltip("播完再等这么久才回流程，留一点黑场余量")]
        [SerializeField] float tailPad = 0.15f;
        [Tooltip("超时保护：比片段长度多出这么多秒还没结束就强制收尾，避免卡住把整个流程锁死")]
        [SerializeField] float timeoutPad = 3f;

        VideoPlayer vp;
        RenderTexture rt;
        readonly List<Renderer> quads = new List<Renderer>();
        Renderer videoQuad;
        Renderer fadeQuad;
        Material videoMat, fadeMat;
        bool screenOn;
        float fadeAmount = 1f;     // 逻辑遮罩值：0 = 全亮，1 = 全黑

        bool hideAfterPlay = true;

        /// <summary>换算后的实际音量（0~1）。-15 dB ≈ 0.178；勾了 mute 直接是 0。</summary>
        public float Volume => mute ? 0f : Mathf.Pow(10f, volumeDb / 20f);
        public bool IsPlaying { get; private set; }
        public VideoClip Clip { get => clip; set => clip = value; }

        void Awake()
        {
            ResolveRefs();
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
            audioOut.spatialBlend = 0f;      // 纯 2D，别让位置影响音量
            audioOut.volume = Volume;
        }

        // ---------------- 对外 ----------------

        /// <summary>播完整个片段（含渐入渐出），流程用 yield return 等它。</summary>
        public IEnumerator PlayRoutine()
        {
            if (!Build()) yield break;

            IsPlaying = true;
            ShowScreen(true);

            // 先把黑场压上：淡入是从这块遮罩退出去，声音也一起从 0 起
            SetFade(1f);
            SetAudio(0f);

            video.Stop();
            video.Play();     // Play 自己会先 Prepare，不用手动调（手动 Prepare 再 Play 反而更慢）

            // 等它真的开始播。**首次解码要好几秒**（实测 2~5 s，取决于片源和机器），
            // 这个等待窗口必须给足：给短了会被误判成"播完了"，整段影片一闪就过去。
            float wait = 0f;
            while (!video.isPlaying && wait < playStartTimeout)
            {
                wait += Time.unscaledDeltaTime;
                yield return null;
            }

            if (!video.isPlaying)
            {
                Debug.LogWarning("[PuqiaoCgVideo] 影片 " + playStartTimeout.ToString("F1")
                                 + " s 内没能开始播放（片源编码 / 解码器问题？），跳过这一段");
                SetAudio(0f);
                IsPlaying = false;
                if (hideAfterPlay) ShowScreen(false);
                yield break;
            }

            float dur = video.length > 0f ? (float)video.length : (float)video.clip.length;
            float start = Time.time;

            // 渐入（画面从黑场退出来，声音同时从 0 抬到设定音量）
            if (fade && fadeIn > 0f)
                yield return FadeTo(0f, 1f, fadeIn);
            else
            {
                SetFade(0f);
                SetAudio(1f);
            }

            // 播到「该淡出」的时刻
            float fadeOutAt = Mathf.Max(fadeIn, dur - (fade ? fadeOut : 0f));
            while (Time.time - start < fadeOutAt)
            {
                // 已经播过一段又停了 = 真的播完了。不能只看 !isPlaying ——
                // 刚起步那一小会儿 isPlaying 还是 false，会被当成"已结束"直接闪过去。
                if (video.time > 0.2 && !video.isPlaying) break;
                if (Time.time - start > dur + timeoutPad) break;      // 卡死保护
                yield return null;
            }

            // 渐出（画面压回黑场，声音一起收到 0）
            if (fade && fadeOut > 0f) yield return FadeTo(1f, 0f, fadeOut);
            else SetFade(1f);

            if (Time.time - start > dur + timeoutPad)
                Debug.LogWarning("[PuqiaoCgVideo] 影片播放超时（" + (Time.time - start).ToString("F1")
                                 + " s / 片段 " + dur.ToString("F1") + " s），已强制收尾");

            if (tailPad > 0f) yield return new WaitForSeconds(tailPad);

            video.Stop();
            SetAudio(0f);
            IsPlaying = false;
            if (hideAfterPlay) ShowScreen(false);
        }

        /// <summary>停止并收起画面（流程被中断时调）。</summary>
        public void StopAndHide()
        {
            if (vp == null) ResolveRefs();
            if (vp != null) vp.Stop();
            IsPlaying = false;
            ShowScreen(false);
        }

        /// <summary>调试：直接把画面摆到某个黑场程度（0 = 全亮，1 = 全黑），不播片。</summary>
        public void PreviewFade(float a)
        {
            if (!Build()) return;
            ShowScreen(true);
            SetFade(Mathf.Clamp01(a));
        }

        // ---------------- 构建 ----------------

        bool Build()
        {
            if (clip == null)
            {
                Debug.LogWarning("[PuqiaoCgVideo] 没有指定 VideoClip，跳过播放");
                return false;
            }

            ResolveRefs();
            if (video == null) return false;

            video.playOnAwake = false;
            video.isLooping = false;
            video.waitForFirstFrame = true;
            video.skipOnDrop = false;
            video.source = VideoSource.VideoClip;
            video.clip = clip;

            // 音轨交给 AudioSource 播，这样音量才好控（-15 dB 乘在 AudioSource 上）
            video.audioOutputMode = VideoAudioOutputMode.AudioSource;
            video.controlledAudioTrackCount = (ushort)Mathf.Max(1, (int)clip.audioTrackCount);
            if (clip.audioTrackCount > 0) video.EnableAudioTrack(0, true);
            video.SetTargetAudioSource(0, audioOut);
            audioOut.volume = Volume;

            if (!autoScreen)
            {
                // 手动挂在某个 Renderer 上（比如大屏 / 幕布）
                video.renderMode = VideoRenderMode.RenderTexture;
                EnsureRenderTexture();
                if (targetRenderer != null) targetRenderer.material.mainTexture = rt;
                return true;
            }

            EnsureRenderTexture();
            video.renderMode = VideoRenderMode.RenderTexture;
            video.targetTexture = rt;

            EnsureScreen();
            if (videoMat != null) videoMat.mainTexture = rt;

            return true;
        }

        void EnsureRenderTexture()
        {
            int w = clip.width > 0 ? (int)clip.width : 1920;
            int h = clip.height > 0 ? (int)clip.height : 1080;

            if (rt != null && rt.width == w && rt.height == h) return;

            if (rt != null)
            {
                rt.Release();
                DestroyImmediate(rt);
            }

            rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32)
            {
                name = "PuqiaoCG_" + w + "x" + h,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            rt.Create();
        }

        Camera Cam
        {
            get
            {
                if (targetCamera != null) return targetCamera;
                targetCamera = Camera.main;
                if (targetCamera == null)
                {
                    foreach (var c in Camera.allCameras)
                        if (c.isActiveAndEnabled) { targetCamera = c; break; }
                }
                return targetCamera;
            }
        }

        /// <summary>
        /// 摆三块面片：黑底（最远）→ 影片 → 黑场遮罩（最近），都**直接挂在相机下**。
        ///
        /// 不要套一层空容器：实测（Unity 6.3 / URP / SinglePassInstanced）挂在
        /// 「相机 → 空物体 → 面片」这种两层结构下的面片完全不渲染 —— 世界位姿、材质、
        /// cullingMask、isVisible 全部正常，但画面上就是不出现；一旦直接挂到相机下立刻可见。
        /// 显隐也不走 SetActive，改关 Renderer，绕开这类激活状态的坑。
        /// </summary>
        void EnsureScreen()
        {
            if (quads.Count > 0) { LayoutScreen(); return; }

            var cam = Cam;
            if (cam == null)
            {
                Debug.LogWarning("[PuqiaoCgVideo] 找不到相机，影片没有显示位置");
                return;
            }

            videoMat = new Material(ScreenShader()) { name = "PuqiaoCG_Video" };
            fadeMat = new Material(OverlayShader()) { name = "PuqiaoCG_Fade" };
            SetFade(1f);

            // 黑底：够大就行，作用是挡住场景，让渐入渐出是从纯黑里出来
            if (blackBackdrop)
            {
                var backMat = new Material(ScreenShader()) { name = "PuqiaoCG_Backdrop" };
                backMat.color = Color.black;
                backMat.SetColor("_BaseColor", Color.black);

                var back = MakeQuad("CG_Backdrop", cam.transform, screenDistance + 0.02f, backMat);
                back.transform.localScale = new Vector3(200f, 200f, 1f);   // 远超视野，够用
                quads.Add(back);
            }

            videoQuad = MakeQuad("CG_Video", cam.transform, screenDistance, videoMat);
            fadeQuad = MakeQuad("CG_Fade", cam.transform, screenDistance - 0.01f, fadeMat);
            quads.Add(videoQuad);
            quads.Add(fadeQuad);

            LayoutScreen();
        }

        static Shader ScreenShader()
        {
            var s = Shader.Find("Universal Render Pipeline/Unlit");
            if (s == null) s = Shader.Find("Unlit/Texture");
            return s;
        }

        static Shader OverlayShader()
        {
            // Sprites/Default 自带 alpha 混合，URP 下也能用，最适合做纯色遮罩
            var s = Shader.Find("Sprites/Default");
            if (s == null) s = Shader.Find("UI/Default");
            return s;
        }

        Renderer MakeQuad(string name, Transform parent, float dist, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = name;

            var col = go.GetComponent<Collider>();
            if (col != null) DestroyImmediate(col);

            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, 0f, dist);
            // Quad 基元的法线是本地 −Z，相机朝 +Z 看，所以**不用转**就是正面朝着镜头。
            // （转 180° 反而变成背面，会被剔掉，画面全空。）
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return r;
        }

        /// <summary>按相机的实际视野和影片宽高比，把画面「完整装进视野」（上下或左右留黑边）。</summary>
        void LayoutScreen()
        {
            if (quads.Count == 0) return;
            var cam = Cam;
            if (cam == null) return;

            // 注意：XR 下 camera.fieldOfView 常常还是序列化的旧值（实测本机 104° 却读 60°），
            // 所以不用它算，改用视口反投影量出该距离上的真实视野宽高。
            float d = screenDistance;
            Vector3 bl = cam.ViewportToWorldPoint(new Vector3(0f, 0f, d));
            Vector3 tr = cam.ViewportToWorldPoint(new Vector3(1f, 1f, d));
            float viewW = Mathf.Abs(tr.x - bl.x);
            float viewH = Mathf.Abs(tr.y - bl.y);

            float aspect = (clip != null && clip.height > 0) ? (float)clip.width / clip.height : 16f / 9f;
            float w = viewW * screenFill;
            float h = w / aspect;
            if (h > viewH * screenFill) { h = viewH * screenFill; w = h * aspect; }

            if (videoQuad != null) videoQuad.transform.localScale = new Vector3(w, h, 1f);
            if (fadeQuad != null) fadeQuad.transform.localScale = new Vector3(w * 1.02f, h * 1.02f, 1f);
        }

        // ---------------- 显隐 / 淡入淡出 ----------------

        void ShowScreen(bool on)
        {
            screenOn = on;
            foreach (var q in quads)
                if (q != null) q.enabled = on;

            // 开的时候按当前遮罩值决定黑场面片要不要出
            if (on) SetFade(fadeAmount);
        }

        void SetFade(float a)
        {
            fadeAmount = Mathf.Clamp01(a);
            if (fadeMat == null) return;

            // 线性空间下 alpha 混合不是"看着线性"的：遮罩 alpha 0.5 时画面还剩 68% 亮度，
            // 渐入渐出会显得前段发闷、后段陡黑。这里按 2.2 反补一次，眼睛里才是匀速的。
            float aLin = 1f - Mathf.Pow(1f - fadeAmount, 2.2f);
            fadeMat.color = new Color(0f, 0f, 0f, aLin);

            if (fadeQuad != null) fadeQuad.enabled = screenOn && fadeAmount > 0.001f;   // 全透明就关掉，省一点填充
        }

        void SetAudio(float k)
        {
            if (audioOut != null) audioOut.volume = Volume * Mathf.Clamp01(k);
        }

        IEnumerator FadeTo(float fadeTarget, float audioTarget, float dur)
        {
            float fromFade = fadeAmount;
            float fromAudio = audioOut != null ? audioOut.volume / Mathf.Max(1e-4f, Volume) : 1f;

            float t = 0f;
            while (t < dur)
            {
                t += Time.unscaledDeltaTime;
                float u = Mathf.Clamp01(t / dur);
                u = u * u * (3f - 2f * u);                       // smoothstep，起收都软
                SetFade(Mathf.Lerp(fromFade, fadeTarget, u));
                SetAudio(Mathf.Lerp(fromAudio, audioTarget, u));
                yield return null;
            }

            SetFade(fadeTarget);
            SetAudio(audioTarget);
        }

        void OnDestroy()
        {
            if (rt != null)
            {
                rt.Release();
                Destroy(rt);
            }
            foreach (var q in quads)
                if (q != null) Destroy(q.gameObject);
            quads.Clear();
        }
    }
}
