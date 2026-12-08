using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 画师流程的最后一段：鉎牛画像 → 湘子桥 → 穿越到清朝。
    ///
    /// 时间轴（最短路径约 16 秒）：
    ///   0 s        播 hs_14，字幕同步
    ///   5 s        铁牛画像淡入，弹出「长按 A 细看」提示
    ///   5 ~ 13 s   等玩家按住 A（1.1 s 判定成功）；8 s 内没按就自动往下走
    ///   语音结束且交互完成 → 画像按墨晕噪声溶解成湘子桥（2 s），停留 1.2 s
    ///   全屏墨晕渐黑（2.6 s）→ 黑屏那一帧把 rig 落到 Birthpoint
    ///   淡入 1.5 s，同时叠上清朝的宣纸层
    ///
    /// 为什么用 A 键而不是 Grip：
    ///   A（PrimaryButton）默认绑的是 XRI 的 Jump，握住 Grip 反而会触发抓取，
    ///   观察段只需要「按一下确认」，所以选 A 并在这段时间内把 Jump 关掉。
    ///
    /// 为什么用 UI 层而不是 URP Renderer Feature：
    ///   1) 现有 Mobile_Renderer 没有任何 feature，新增要按 RenderGraph 重写，风险大；
    ///   2) 用户要求「UI 保持清晰」，UI 层可以用 sortingOrder 精确分层，后处理做不到；
    ///   3) PICO 上全屏采样很贵，UI 只多一两个半透明 drawcall。
    ///
    /// 铁律：传送只改 XR Origin 的 transform，**绝不碰 Main Camera 的 localPosition**
    /// （相机局部位姿归 TrackedPoseDriver 独占，动一下就是持续抖动 + 眩晕）。
    /// </summary>
    [DisallowMultipleComponent]
    public class HuashiTransmigration : MonoBehaviour
    {
        [Header("语音与字幕")]
        [Tooltip("hs_14：客官，看你始终惦记着这鉎牛的过去……")]
        [SerializeField] AudioClip speechClip;
        [TextArea(2, 4)]
        [SerializeField] string speechSubtitle;

        [Header("画像")]
        [Tooltip("铁牛画像的 CanvasGroup（相机下的 HuashiPainting）")]
        [SerializeField] CanvasGroup paintingGroup;
        [Tooltip("铁牛画像的 Image，运行时会把材质换成本地实例")]
        [SerializeField] Image paintingImage;
        [Tooltip("PaintingDissolve 材质源资产")]
        [SerializeField] Material paintingDissolveSource;
        [Tooltip("语音第几秒把画像重新亮出来")]
        [SerializeField] float revealAtSecond = 5f;
        [SerializeField] float paintingFadeIn = 0.5f;

        [Header("长按提示")]
        [SerializeField] CanvasGroup hintGroup;
        [SerializeField] float hintFadeIn = 0.3f;

        [Header("转场层")]
        [Tooltip("全屏墨晕层（相机下，sortingOrder 最高）")]
        [SerializeField] CanvasGroup inkLayerGroup;
        [Tooltip("墨晕层的 RawImage（自绘 shader 必须用 RawImage，UGUI Image 没 sprite 时 UV 全是 0）")]
        [SerializeField] RawImage inkLayerImage;
        [Tooltip("PaperInkTransition 材质源资产")]
        [SerializeField] Material inkTransitionSource;

        [Header("清朝纸层")]
        [Tooltip("宣纸常驻层（相机下，sortingOrder 低于所有 UI）")]
        [SerializeField] CanvasGroup paperOverlayGroup;

        [Header("传送")]
        [SerializeField] Transform birthpoint;
        [SerializeField] Transform rig;
        [Tooltip("清朝根物体，传送后确保它是激活的")]
        [SerializeField] GameObject qingchaoRoot;
        [Tooltip("民国根物体。传送时会跟清朝互换位置，避免两套几何在同一坐标互相穿插")]
        [SerializeField] GameObject minguoRoot;
        [Tooltip("传送时把清朝整块挪到原点附近。清朝原在 x=-44341，float32 在 44 km 处精度只有 3.9 mm，手柄和射线会一直跳格")]
        [SerializeField] bool recenterQingchao = true;
        [Tooltip("在 Birthpoint 自身朝向上叠加的角度偏移（度）。朝向完全由 Birthpoint 决定，这里只做微调")]
        [SerializeField] float yawOffset = 0f;
        [Tooltip("从 Birthpoint 往下找地面的最大距离")]
        [SerializeField] float groundProbeDistance = 12f;

        [Header("输入")]
        [Tooltip("长按判定用哪只手；默认右手 A 键")]
        [SerializeField] bool useRightHandButton = true;
        [SerializeField] float holdSeconds = 1.1f;
        [Tooltip("提示出现后多久没按就自动继续（秒）")]
        [SerializeField] float holdTimeout = 8f;

        [Header("落地后接管")]
        [Tooltip("清朝第一节（pb_1/pb_2/pb_3 旁白 + 韩愈登场）。淡入结束后调用它的 Begin()")]
        [SerializeField] Shijian1Flow arrivingFlow;

        [Header("调试")]
        [Tooltip("勾上后进入 Play 直接跳到「已传送、清朝第一节开头」：\n跳过画师整段流程（语音/长按/溶解/墨晕），不做黑屏过渡。\n测第二节、第三节时开着它省时间；测正式流程时取消勾选即可")]
        [SerializeField] bool debugStartAtQingchao = false;

        [Header("节奏")]
        [SerializeField] float dissolveDuration = 2f;
        [Tooltip("溶解完成后停留多久，让玩家看清湘子桥")]
        [SerializeField] float bridgeHoldSeconds = 1.2f;
        [SerializeField] float inkOutDuration = 2.6f;
        [SerializeField] float blackHoldSeconds = 0.35f;
        [SerializeField] float inkInDuration = 1.5f;
        [SerializeField] float gap = 0.3f;

        [Header("音频")]
        [SerializeField] AudioSource voice;
        [SerializeField] SubtitlePlayer subtitle;

        public bool Running { get; private set; }

        Material paintingMat;
        Material inkMat;
        InputAction holdAction;
        GameObject jumpRoot;
        bool jumpWasActive;
        float savedPaperAlpha;

        static readonly int ProgressId = Shader.PropertyToID("_Progress");

        // ---------------------------------------------------------------- 生命周期

        void Awake()
        {
            if (paintingImage == null && paintingGroup != null)
                paintingImage = paintingGroup.GetComponentInChildren<Image>(true);
            if (inkLayerImage == null && inkLayerGroup != null)
                inkLayerImage = inkLayerGroup.GetComponentInChildren<RawImage>(true);

            if (paintingImage != null && paintingDissolveSource != null)
            {
                paintingMat = new Material(paintingDissolveSource);
                paintingImage.material = paintingMat;
            }
            if (inkLayerImage != null && inkTransitionSource != null)
            {
                inkMat = new Material(inkTransitionSource);
                inkLayerImage.material = inkMat;
            }

            if (voice == null) voice = GetComponentInChildren<AudioSource>(true);
            if (subtitle == null)
            {
                var cam = Camera.main;
                if (cam != null) subtitle = cam.GetComponentInChildren<SubtitlePlayer>(true);
            }
            if (rig == null)
            {
                var go = GameObject.Find("SYSTEMS/XR Origin (XR Rig)");
                if (go != null) rig = go.transform;
            }
            if (rig == null)
            {
                var xo = FindAnyObjectByType<Unity.XR.CoreUtils.XROrigin>();
                if (xo != null) rig = xo.transform;
            }

            if (savedPaperAlpha <= 0f && paperOverlayGroup != null) savedPaperAlpha = paperOverlayGroup.alpha;

            BuildHoldAction();
            ResetVisuals();
        }

        void OnDisable()
        {
            holdAction?.Disable();
            holdAction?.Dispose();
            holdAction = null;

            if (jumpRoot != null) jumpRoot.SetActive(jumpWasActive);
        }

        // ---------------------------------------------------------------- 调试直入

        /// <summary>
        /// 调试用：上场就把状态摆成「画师流程已经跑完、人站在清朝 Birthpoint」，
        /// 然后直接调第一节的 Begin()。不播任何过渡，进 Play 一两帧后就是清朝。
        /// </summary>
        void Start()
        {
            if (debugStartAtQingchao) StartCoroutine(DebugStartAtQingchaoRoutine());
        }

        IEnumerator DebugStartAtQingchaoRoutine()
        {
            // 等 XR Origin 的跟踪、场景里各 Awake 跑完（少等一帧相机还没贴头）
            yield return null;
            yield return null;

            // 画面摆成「墨晕已经淡完、宣纸层常驻」的样子
            ResetVisuals();
            if (inkMat != null) inkMat.SetFloat(ProgressId, 0f);
            if (paintingMat != null) paintingMat.SetFloat(ProgressId, 0f);
            if (paintingGroup != null) paintingGroup.alpha = 0f;
            if (hintGroup != null) hintGroup.alpha = 0f;

            // 两区互换 + rig 落到 Birthpoint + 关 Jump
            TeleportToQingchao();

            float paperTarget = savedPaperAlpha > 0f ? savedPaperAlpha : 1f;
            if (inkMat != null) inkMat.SetFloat(ProgressId, 0f);
            if (paperOverlayGroup != null) paperOverlayGroup.alpha = paperTarget;

            Finish();

            yield return null;

            if (arrivingFlow != null) arrivingFlow.Begin();
        }

        void BuildHoldAction()
        {
            // A 键（右手手柄 PrimaryButton）。XRI 默认把它绑给 Jump，
            // 所以进入观察段时要把 Jump 关掉，否则按一下人先跳一下。
            holdAction = new InputAction("HuashiHoldA", InputActionType.Button);
            string hand = useRightHandButton ? "RightHand" : "LeftHand";
            holdAction.AddBinding("<XRController>{" + hand + "}/{PrimaryButton}");
            holdAction.Enable();
        }

        /// <summary>进入前先把所有层复位，避免上一轮留下的残留状态。</summary>
        void ResetVisuals()
        {
            if (paintingGroup != null) paintingGroup.alpha = 0f;
            if (paintingMat != null) paintingMat.SetFloat(ProgressId, 0f);
            if (hintGroup != null) hintGroup.alpha = 0f;
            if (inkMat != null) inkMat.SetFloat(ProgressId, 0f);
            if (paperOverlayGroup != null) paperOverlayGroup.alpha = 0f;
        }

        // ---------------------------------------------------------------- 主流程

        /// <summary>由 <see cref="HuashiFlow"/> 在讲解段结束后接管，跑完再回 Done。</summary>
        public IEnumerator Run()
        {
            if (Running) yield break;
            Running = true;

            ResetVisuals();
            SetJumpEnabled(false);

            yield return SpeakAndWaitForHold();
            yield return DissolvePainting();
            yield return InkOut();
            TeleportToQingchao();
            yield return new WaitForSeconds(blackHoldSeconds);
            yield return InkIn();

            // 先收尾再开口：Finish() 会顺手把字幕收起（HideLine），
            // 如果放在 Begin() 之后，第一句旁白的字幕会在同一帧被抹掉，pb_1 就一句都看不到。
            Finish();

            // 画面完全回来之后再开口，避免旁白叠在墨晕里
            if (arrivingFlow != null) arrivingFlow.Begin();

            Running = false;
        }

        // ---------------------------------------------------------------- 第一段：语音 + 长按

        IEnumerator SpeakAndWaitForHold()
        {
            if (voice != null && speechClip != null)
            {
                voice.Stop();
                voice.clip = speechClip;
                voice.time = 0f;
                voice.Play();
            }
            if (subtitle != null && !string.IsNullOrEmpty(speechSubtitle))
                subtitle.ShowLine(speechSubtitle);

            float clipLength = speechClip != null ? speechClip.length : 6f;
            float revealTime = Mathf.Clamp(revealAtSecond, 0.2f, clipLength);
            float deadline = revealTime + Mathf.Max(1f, holdTimeout);

            bool revealed = false;
            bool holdSatisfied = false;
            float held = 0f;
            float t = 0f;

            while (true)
            {
                t += Time.deltaTime;

                if (!revealed && t >= revealTime)
                {
                    revealed = true;
                    StartCoroutine(FadeGroup(paintingGroup, 1f, paintingFadeIn));
                    StartCoroutine(FadeGroup(hintGroup, 1f, hintFadeIn));
                }

                if (revealed && !holdSatisfied)
                {
                    bool pressed = holdAction != null && holdAction.IsPressed();
                    if (pressed)
                    {
                        held += Time.deltaTime;
                        if (held >= holdSeconds) holdSatisfied = true;
                    }
                    else held = 0f;

                    if (t >= deadline) holdSatisfied = true;
                }

                bool speechDone = t >= clipLength;
                if (speechDone && holdSatisfied) break;

                yield return null;
            }

            if (subtitle != null) subtitle.HideLine();
            if (hintGroup != null) hintGroup.alpha = 0f;
            if (gap > 0f) yield return new WaitForSeconds(gap);
        }

        // ---------------------------------------------------------------- 第二段：画像溶解

        IEnumerator DissolvePainting()
        {
            if (paintingMat == null || dissolveDuration <= 0f) yield break;

            float t = 0f;
            while (t < dissolveDuration)
            {
                t += Time.deltaTime;
                float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / dissolveDuration));
                paintingMat.SetFloat(ProgressId, k);
                yield return null;
            }
            paintingMat.SetFloat(ProgressId, 1f);

            if (bridgeHoldSeconds > 0f) yield return new WaitForSeconds(bridgeHoldSeconds);
        }

        // ---------------------------------------------------------------- 第三段：墨晕渐黑

        IEnumerator InkOut()
        {
            float t = 0f;
            while (t < inkOutDuration)
            {
                t += Time.deltaTime;
                float k = Mathf.Clamp01(t / inkOutDuration);
                // 前段慢、后段快，像墨色浸透纸背
                float curved = k * k * (3f - 2f * k);
                if (inkMat != null) inkMat.SetFloat(ProgressId, curved);
                yield return null;
            }
            if (inkMat != null) inkMat.SetFloat(ProgressId, 1f);
        }

        // ---------------------------------------------------------------- 第四段：传送

        /// <summary>
        /// 把清朝挪到原点、民国让到清朝原来的位置。
        ///
        /// 两区是同一座桥的两份拷贝，局部坐标完全一致（Guangjiqiao 都是 local -14.27），
        /// 所以整块平移不会破坏任何相对关系，Birthpoint 也跟着一起走。
        /// 换完之后玩家附近的世界坐标落在 0 附近，float32 精度从 3.9 mm 恢复到微米级，
        /// 手柄和射线的抖动就消失了；同时两套几何分处 44 km，不会互相穿插、不会 z-fighting。
        /// </summary>
        void SwapEraOrigins()
        {
            if (!recenterQingchao || qingchaoRoot == null) return;

            Vector3 qc = qingchaoRoot.transform.position;
            if (Mathf.Abs(qc.x) < 1000f) return;   // 已经换过，别把民国也搬到原点

            Vector3 mg = minguoRoot != null ? minguoRoot.transform.position : Vector3.zero;

            qingchaoRoot.transform.position = new Vector3(0f, qc.y, qc.z);
            if (minguoRoot != null) minguoRoot.transform.position = new Vector3(qc.x, mg.y, mg.z);
        }

        void TeleportToQingchao()
        {
            SwapEraOrigins();

            if (birthpoint != null && rig != null)
            {
                Vector3 target = birthpoint.position;

                // Birthpoint 正下方可能是桥墩顶（比桥面低几厘米）或板缝，
                // 所以中心 + 四周各探一次，取最高的那一层当落脚面。
                float bestY = float.NegativeInfinity;
                for (int i = 0; i <= 4; i++)
                {
                    Vector3 offset = i == 0 ? Vector3.zero : new Vector3(
                        Mathf.Cos((i - 1) * Mathf.PI * 0.5f),
                        0f,
                        Mathf.Sin((i - 1) * Mathf.PI * 0.5f)) * 0.8f;
                    Vector3 origin = target + offset + Vector3.up * 2f;

                    RaycastHit hit;
                    if (Physics.Raycast(origin, Vector3.down, out hit, groundProbeDistance, ~0, QueryTriggerInteraction.Ignore))
                    {
                        if (hit.point.y > bestY) bestY = hit.point.y;
                    }
                }
                if (bestY > float.NegativeInfinity) target.y = bestY;

                float yaw = birthpoint.eulerAngles.y + yawOffset;

                rig.position = target;
                rig.rotation = Quaternion.Euler(0f, yaw, 0f);
            }

            if (qingchaoRoot != null) qingchaoRoot.SetActive(true);

            // 画像和墨层留在民国那边，别带到清朝
            if (paintingGroup != null) paintingGroup.alpha = 0f;
            if (paintingMat != null) paintingMat.SetFloat(ProgressId, 0f);
            if (paperOverlayGroup != null) paperOverlayGroup.gameObject.SetActive(true);
        }

        IEnumerator InkIn()
        {
            float paperTarget = savedPaperAlpha > 0f ? savedPaperAlpha : 1f;

            float t = 0f;
            while (t < inkInDuration)
            {
                t += Time.deltaTime;
                float k = Mathf.Clamp01(t / inkInDuration);
                float eased = 1f - (1f - k) * (1f - k);

                if (inkMat != null) inkMat.SetFloat(ProgressId, 1f - eased);
                if (paperOverlayGroup != null) paperOverlayGroup.alpha = paperTarget * eased;
                yield return null;
            }
            if (inkMat != null) inkMat.SetFloat(ProgressId, 0f);
            if (paperOverlayGroup != null) paperOverlayGroup.alpha = paperTarget;
        }

        // ---------------------------------------------------------------- 收尾

        void Finish()
        {
            if (subtitle != null) subtitle.HideLine();
            if (hintGroup != null) hintGroup.alpha = 0f;
            SetJumpEnabled(true);
        }

        /// <summary>
        /// 只关跳跃，不动移动。
        /// A 键在 XRI 默认动作里绑的是 Jump，观察段按 A 不能让人蹦起来。
        /// </summary>
        void SetJumpEnabled(bool on)
        {
            if (rig == null) return;

            if (jumpRoot == null)
            {
                var t = rig.Find("Locomotion/Jump");
                if (t != null) jumpRoot = t.gameObject;
            }
            if (jumpRoot == null) return;

            if (on)
            {
                // 只恢复本来开着的，别把原本就关掉的打开
                if (jumpWasActive) jumpRoot.SetActive(true);
            }
            else
            {
                jumpWasActive = jumpRoot.activeSelf;
                jumpRoot.SetActive(false);
            }
        }

        // ---------------------------------------------------------------- 工具

        IEnumerator FadeGroup(CanvasGroup group, float target, float duration)
        {
            if (group == null) yield break;

            float from = group.alpha;
            float t = 0f;
            float dur = Mathf.Max(0.01f, duration);

            while (t < dur)
            {
                t += Time.deltaTime;
                group.alpha = Mathf.Lerp(from, target, Mathf.SmoothStep(0f, 1f, t / dur));
                yield return null;
            }
            group.alpha = target;
        }

        [ContextMenu("Debug 直接播放传送段")]
        void DebugRun()
        {
            StartCoroutine(Run());
        }
    }
}
