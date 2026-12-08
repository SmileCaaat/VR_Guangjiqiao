using System.Collections;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 清朝第一节（挂在 `QINGCHAO/shijian1` 上）：玩家穿越落地后的旁白 + 韩愈登场。
    ///
    ///   到达 → pb_1「你已经到了韩江之上」→ pb_2「眼前这片江水……」   （纯旁白）
    ///   然后 → pb_3「远处的韩文公祠……」响起的同一帧：
    ///            韩愈在 point1 渐显 → 沿 point1→point2 走到 point2
    ///   到点 → Right Turn 90（转 90° 面朝江面 / -X）
    ///   转身 → hy_1 / hy_2，说的时候在 HandGesture / HeadNod 之间随机比划
    ///
    /// 走路：片段把前移烘进了 Hips，根节点匀速前进、同时把 Hips 的前移量反向补给模型，
    /// 两者相抵，脚钉在地上不打滑；高度按 point1 → point2 的直线插值。
    ///
    /// 转身片段本身把身体转了约 102°，而我们要的是精确 90°：
    /// 转身播完的瞬间开始「根节点补 +90°、姿势回 Idle」的同步过渡，视觉上只有一点点回正，不会甩头。
    /// </summary>
    [DisallowMultipleComponent]
    public class Shijian1Flow : MonoBehaviour
    {
        [System.Serializable]
        public class Line
        {
            public AudioClip clip;
            [TextArea(1, 3)] public string subtitle;
        }

        [Header("角色")]
        [Tooltip("韩愈根节点（HanYu prefab 实例）")]
        [SerializeField] Transform hanYuRoot;
        [Tooltip("动作状态机（同一物体上）")]
        [SerializeField] QcCharacterActor hanYuActor;
        [Tooltip("Animator（同一物体上）")]
        [SerializeField] Animator hanYuAnimator;
        [Tooltip("渐显组件（同一物体上）")]
        [SerializeField] CharacterFader hanYuFader;

        [Header("点位")]
        [SerializeField] Transform point1;
        [SerializeField] Transform point2;

        [Header("语音 / 字幕")]
        [Tooltip("旁白音源（2D），pb_1 / pb_2 / pb_3 走它")]
        [SerializeField] AudioSource narration;
        [Tooltip("留空则自动找相机上的")]
        [SerializeField] SubtitlePlayer subtitle;
        [Tooltip("落地后的两段旁白：pb_1 → pb_2")]
        [SerializeField] Line[] arrivalLines = new Line[0];
        [Tooltip("韩愈出场时播的旁白：pb_3（和走路同时开始）")]
        [SerializeField] Line[] walkLines = new Line[0];
        [Tooltip("韩愈的台词：hy_1 → hy_2（走他的 3D 音源）")]
        [SerializeField] Line[] talkLines = new Line[0];

        [Header("动作状态名")]
        [SerializeField] string walkState = "Walk";
        [SerializeField] string turnState = "TurnRight90";
        [SerializeField] string idleState = "Idle";

        [Header("节奏 / 参数")]
        [Tooltip("韩愈渐显用时（秒）")]
        [SerializeField] float fadeInDuration = 1.2f;
        [Tooltip("走路速度（米/秒）。片段本身约 0.57 m/s，这里给 0.9 会适度加快")]
        [SerializeField] float walkSpeed = 0.9f;
        [Tooltip("Walk 片段原生的前进速度（米/秒），用来换算 animator.speed。实测 0.793 m / 1.4 s，模型 1.68 倍缩放后约 0.95")]
        [SerializeField] float naturalWalkSpeed = 0.883f;
        [Tooltip("转身角度（度，正数 = 向右转）")]
        [SerializeField] float turnDegrees = 90f;
        [Tooltip("转身收尾时根节点补角度 + 回 Idle 的过渡时长（秒）")]
        [SerializeField] float turnBlend = 0.35f;
        [Tooltip("句与句之间的气口（秒）")]
        [SerializeField] float gap = 0.25f;
        [Tooltip("最后一句说完后停留多久开始渐隐（秒）")]
        [SerializeField] float fadeOutDelay = 0.5f;
        [Tooltip("渐隐用时（秒）")]
        [SerializeField] float fadeOutDuration = 1.0f;
        [Tooltip("本段结束后接着播的下一节")]
        [SerializeField] Shijian2Flow nextFlow;

        Coroutine routine;
        bool running;

        public bool IsPlaying => running;

        void Awake()
        {
            if (subtitle == null)
            {
                var cam = Camera.main;
                if (cam != null) subtitle = cam.GetComponentInChildren<SubtitlePlayer>(true);
            }
            if (hanYuActor == null && hanYuRoot != null) hanYuActor = hanYuRoot.GetComponent<QcCharacterActor>();
            if (hanYuAnimator == null && hanYuRoot != null) hanYuAnimator = hanYuRoot.GetComponentInChildren<Animator>(true);
            if (hanYuFader == null && hanYuRoot != null) hanYuFader = hanYuRoot.GetComponent<CharacterFader>();

            // 登场前先藏起来（不要 SetActive(false)：OnEnable 会触发一次待机动作）
            if (hanYuFader != null) hanYuFader.HideImmediate();
            if (hanYuRoot != null) hanYuRoot.gameObject.SetActive(false);
        }

        /// <summary>玩家落地后由 HuashiTransmigration 调用。</summary>
        [ContextMenu("▶ 播放第一节")]
        public void Begin()
        {
            if (running) return;
            routine = StartCoroutine(Run());
        }

        void OnDisable()
        {
            if (routine != null) { StopCoroutine(routine); routine = null; }
            running = false;
        }

        IEnumerator Run()
        {
            running = true;

            for (int i = 0; i < arrivalLines.Length; i++)
                yield return PlayLine(arrivalLines[i], narration);

            if (hanYuRoot != null && point1 != null && point2 != null)
            {
                PrepareHanYu();

                // pb_3 与「渐显 + 起步」同一帧开始
                yield return PlayLine(walkLines.Length > 0 ? walkLines[0] : null, narration, startWalkFirst: true);

                // 旁白可能比走得快，走完再往下
                while (walking) yield return null;

                yield return DoTurn();
            }

            if (hanYuActor != null) hanYuActor.enabled = true;

            for (int i = 0; i < talkLines.Length; i++)
            {
                var line = talkLines[i];
                if (line == null || line.clip == null) continue;

                if (hanYuActor != null) hanYuActor.StartSpeaking();
                yield return PlayLine(line, hanYuActor != null ? hanYuActor.Voice : narration);
                if (hanYuActor != null) hanYuActor.PlayIdle();
            }

            if (subtitle != null) subtitle.HideLine();

            // 站定后恢复随手势待机
            if (hanYuActor != null) hanYuActor.enabled = true;

            // 收尾：停留 0.5 s 后渐隐，退场后把场子交给第二节
            if (fadeOutDelay > 0f) yield return new WaitForSeconds(fadeOutDelay);
            if (hanYuFader != null)
            {
                float dur = Mathf.Max(0.05f, fadeOutDuration);
                float t = 0f;
                while (t < dur)
                {
                    t += Time.deltaTime;
                    hanYuFader.SetAlpha(1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / dur)));
                    yield return null;
                }
                hanYuFader.SetAlpha(0f);
            }
            if (hanYuRoot != null) hanYuRoot.gameObject.SetActive(false);

            running = false;
            routine = null;

            if (nextFlow != null) nextFlow.Begin();
        }

        // ---------------------------------------------------------------- 登场 / 走位

        void PrepareHanYu()
        {
            hanYuRoot.gameObject.SetActive(true);
            hanYuRoot.position = Grounded(point1.position);

            Vector3 dir = point2.position - point1.position;
            dir.y = 0f;
            if (dir.sqrMagnitude > 0.0001f)
                hanYuRoot.rotation = Quaternion.LookRotation(dir.normalized, Vector3.up);

            if (hanYuFader != null)
            {
                hanYuFader.SetAlpha(0f);
                hanYuFader.HideImmediate();
            }

            if (hanYuActor != null) hanYuActor.enabled = false;
        }

        bool walking;

        /// <summary>
        /// 渐显 + 从 point1 匀速走到 point2。
        ///
        /// Mixamo 的行走片段把「身体前移」烘进了 Hips：1.4 s 走 0.793 m（约 0.57 m/s），
        /// 直接循环播会让模型每 1.4 s 往前蹿 0.79 m 再弹回来。这里不去动根位移，
        /// 而是每帧把「有 Animator 的那个子物体」往反方向平移同样的距离，把身体钉在根节点上，
        /// 再让根节点按 <see cref="walkSpeed"/> 前进 —— 两者相抵，落脚点正好钉在地上，不打滑。
        /// </summary>
        IEnumerator WalkRoutine()
        {
            walking = true;

            if (hanYuFader != null)
            {
                float t = 0f;
                while (t < fadeInDuration)
                {
                    t += Time.deltaTime;
                    // 用 SmoothStep 收放两端，线性 alpha 看着像「一下子冒出来」
                    hanYuFader.SetAlpha(Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / fadeInDuration)));
                    yield return null;
                }
                hanYuFader.SetAlpha(1f);
            }

            float speed = Mathf.Max(0.1f, walkSpeed);
            hanYuAnimator.applyRootMotion = false;
            hanYuAnimator.speed = speed / Mathf.Max(0.1f, naturalWalkSpeed);
            PlayState(walkState);

            Transform model = hanYuAnimator.transform;
            modelRoot = model;
            Vector3 modelBase = model.localPosition;
            modelBaseLocalY = modelBase.y;

            Transform hips = FindHips(model);
            Vector3 hipsBase = Vector3.zero;
            if (hips != null) hipsBase = model.InverseTransformPoint(hips.position);

            Vector3 from = Grounded(point1.position);
            Vector3 to = Grounded(point2.position);
            Vector3 flat = new Vector3(to.x - from.x, 0f, to.z - from.z);
            float total = flat.magnitude;
            if (total < 0.01f) total = 0.01f;
            Vector3 dir = flat / total;

            float traveled = 0f;

            // 第一帧先把 hips 基准记下来（Play 之后姿势才生效）
            yield return null;
            if (hips != null) hipsBase = model.InverseTransformPoint(hips.position);

            while (traveled < total)
            {
                traveled += speed * Time.deltaTime;
                float k = Mathf.Clamp01(traveled / total);

                // 根节点沿直线走，高度在两端之间线性插值。
                Vector3 pos = from + dir * (total * k);
                pos.y = Mathf.Lerp(from.y, to.y, k);
                hanYuRoot.position = pos;

                // 把 Hips 在模型内的前移量反向补给模型，使身体钉在根节点上。
                // 循环到片段开头时 hips 会跳回 0，模型则同步前移，视觉上是连续的。
                if (hips != null)
                {
                    Vector3 hipsInModel = model.InverseTransformPoint(hips.position);
                    Vector3 delta = hipsInModel - hipsBase;
                    delta.y = 0f;
                    // hipsInModel 是模型局部空间（未含 1.68 倍缩放），换回父空间要乘 scale
                    model.localPosition = modelBase - model.localRotation * Vector3.Scale(delta, model.localScale);
                }

                yield return null;
            }

            hanYuRoot.position = to;
            hanYuAnimator.speed = 1f;

            walking = false;
        }

        /// <summary>转身 90°（面朝江面），并补偿片段自带的约 102° 旋转。</summary>
        IEnumerator DoTurn()
        {
            float yaw0 = hanYuRoot.eulerAngles.y;
            float len = ClipLength(turnState, 1.3f);
            float blend = 0.25f;

            hanYuAnimator.applyRootMotion = false;
            hanYuAnimator.speed = 1f;

            // 走路把模型往后抵了一段（最多一个步幅），转身片段从原位起步，
            // 所以用交叉淡入 + 同步把那段抵偿归零，避免换动作时整个人往后弹一下。
            CrossFade(turnState, blend);

            if (modelRoot != null)
            {
                // 只把「走路抵偿」的水平偏移收回去，y（脚底贴地的那段高度）必须保留，
                // 否则这里归零会让人物整个沉下去一个脚底偏移（韩愈 34 cm）。
                Vector3 off = modelRoot.localPosition;
                Vector3 done = new Vector3(0f, modelBaseLocalY, 0f);
                float t0 = 0f;
                while (t0 < blend)
                {
                    t0 += Time.deltaTime;
                    modelRoot.localPosition = Vector3.Lerp(off, done, t0 / blend);
                    yield return null;
                }
                modelRoot.localPosition = done;
            }
            else
            {
                yield return new WaitForSeconds(blend);
            }

            if (len > blend) yield return new WaitForSeconds(len - blend);

            // 片段结束时身体已经转过去了（姿势里带的），这里让根节点补上我们要的角度，
            // 同时把姿势过渡回 Idle —— 两者线性同步，视觉上只是在最后微微回正。
            float t = 0f;
            float dur = Mathf.Max(0.05f, turnBlend);
            CrossFade(idleState, dur);

            while (t < dur)
            {
                t += Time.deltaTime;
                float k = Mathf.SmoothStep(0f, 1f, t / dur);
                var e = hanYuRoot.eulerAngles;
                hanYuRoot.rotation = Quaternion.Euler(0f, Mathf.LerpAngle(yaw0, yaw0 + turnDegrees, k), 0f);
                yield return null;
            }

            hanYuRoot.rotation = Quaternion.Euler(0f, yaw0 + turnDegrees, 0f);
        }

        // ---------------------------------------------------------------- 工具

        Transform modelRoot;
        float modelBaseLocalY;

        /// <summary>
        /// 点位标记常摆在地面之上（point1 悬空 0.57 m）。走位前先往下打一条射线，
        /// 拿真实地面当落脚面，否则人会一路飘着走过去。
        /// </summary>
        static Vector3 Grounded(Vector3 marker)
        {
            RaycastHit hit;
            if (Physics.Raycast(marker + Vector3.up * 2f, Vector3.down, out hit, 6f, ~0, QueryTriggerInteraction.Ignore))
                return hit.point;
            return marker;
        }

        static Transform FindHips(Transform model)
        {
            foreach (var t in model.GetComponentsInChildren<Transform>(true))
                if (t.name.Contains("Hips")) return t;
            return null;
        }

        // ---------------------------------------------------------------- 工具

        IEnumerator PlayLine(Line line, AudioSource src, bool startWalkFirst = false)
        {
            if (startWalkFirst && !walking && hanYuRoot != null)
                StartCoroutine(WalkRoutine());

            if (line == null || line.clip == null) yield break;

            if (src != null)
            {
                src.Stop();
                src.clip = line.clip;
                src.loop = false;
                src.time = 0f;
                src.Play();
            }

            if (subtitle != null && !string.IsNullOrEmpty(line.subtitle)) subtitle.ShowLine(line.subtitle);

            float dur = line.clip.length;
            float t = 0f;
            while (t < dur) { t += Time.deltaTime; yield return null; }

            if (subtitle != null) subtitle.HideLine();
            if (gap > 0f) yield return new WaitForSeconds(gap);
        }

        void PlayState(string state)
        {
            if (hanYuAnimator == null || string.IsNullOrEmpty(state)) return;
            hanYuAnimator.Play(state, 0, 0f);
        }

        void CrossFade(string state, float duration)
        {
            if (hanYuAnimator == null || string.IsNullOrEmpty(state)) return;
            hanYuAnimator.CrossFadeInFixedTime(state, duration, 0);
        }

        float ClipLength(string state, float fallback)
        {
            if (hanYuAnimator == null || hanYuAnimator.runtimeAnimatorController == null) return fallback;
            foreach (var c in hanYuAnimator.runtimeAnimatorController.animationClips)
                if (c != null && c.name == state) return c.length;
            return fallback;
        }
    }
}
