using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Unity.XR.CoreUtils;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Gravity;

namespace CustomXR
{
    /// <summary>
    /// 玩家登录后的开场旁白。
    /// 当前项目没有独立登录脚本，因此默认在 XR Rig 与主相机就绪后自动触发；
    /// 接入正式登录流程时，调用 OnPlayerLoggedIn() 即可。
    /// 旁白全部播放完成前锁定 XR 移动、转向、瞬移、攀爬和抓取移动，但保留重力。
    /// </summary>
    [DefaultExecutionOrder(-1000)]
    [DisallowMultipleComponent]
    public class LoginNarrationController : MonoBehaviour
    {
        [Header("旁白")]
        [SerializeField] private AudioClip[] narrationClips;
        [SerializeField, Min(0f)] private float startDelay = 0.35f;
        [SerializeField, Range(0f, 1f)] private float voiceVolume = 1f;

        [Header("字幕")]
        [Tooltip("留空自动找相机上的 SubtitlePlayer")]
        [SerializeField] private CustomXR.Interactions.SubtitlePlayer subtitle;
        [Tooltip("与 narrationClips 一一对应的字幕文本，某一项留空则那一段不显示字幕")]
        [SerializeField] private string[] narrationTexts;

        [Header("触发")]
        [Tooltip("当前项目没有登录界面，默认在 XR Rig 和主相机就绪后自动播放")]
        [SerializeField] private bool autoStartWhenPlayerReady = true;
        [SerializeField] private bool playOncePerSession = true;

        [Header("玩家")]
        [Tooltip("留空自动查找场景中的 XR Origin")]
        [SerializeField] private Transform playerRig;

        private AudioSource voice;
        private Coroutine playRoutine;
        private readonly List<LocomotionProvider> disabledProviders = new List<LocomotionProvider>();
        private bool hasPlayed;
        private bool movementLocked;
        private bool isPlaying;
        private bool finished;

        public static LoginNarrationController Instance { get; private set; }
        public bool IsPlaying => isPlaying;
        public bool IsMovementLocked => movementLocked;
        /// <summary>开场旁白是否已经结束（含未播报就结束的情况）。其他旁白用它排先后。</summary>
        public bool IsFinished => finished;
        public event Action NarrationFinished;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Debug.LogWarning("场景中存在多个 LoginNarrationController，仅保留第一个。", this);
                enabled = false;
                return;
            }

            Instance = this;
            ResolvePlayerRig();
            EnsureVoiceSource();
            LockMovement();
        }

        private void Start()
        {
            if (autoStartWhenPlayerReady)
                StartCoroutine(WaitForPlayerReadyAndStart());
        }

        private void ResolvePlayerRig()
        {
            if (playerRig != null) return;

            XROrigin origin = FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
            if (origin != null) playerRig = origin.transform;
        }

        private void EnsureVoiceSource()
        {
            voice = GetComponent<AudioSource>();
            if (voice == null)
                voice = gameObject.AddComponent<AudioSource>();

            voice.playOnAwake = false;
            voice.loop = false;
            voice.spatialBlend = 0f;
            voice.dopplerLevel = 0f;
            voice.volume = voiceVolume;
        }

        private IEnumerator WaitForPlayerReadyAndStart()
        {
            if (startDelay > 0f)
                yield return new WaitForSecondsRealtime(startDelay);

            float waited = 0f;
            while (waited < 15f)
            {
                bool rigReady = playerRig == null || playerRig.gameObject.activeInHierarchy;
                if (rigReady && Camera.main != null)
                    break;

                waited += Time.unscaledDeltaTime;
                yield return null;
            }

            OnPlayerLoggedIn();
        }

        /// <summary>
        /// 正式登录成功时调用。自动触发已开启时重复调用不会重播。
        /// </summary>
        public void OnPlayerLoggedIn()
        {
            if (isPlaying) return;
            if (hasPlayed && playOncePerSession) return;

            hasPlayed = true;
            if (playRoutine != null)
                StopCoroutine(playRoutine);

            LockMovement();
            playRoutine = StartCoroutine(PlayNarrationRoutine());
        }

        private IEnumerator PlayNarrationRoutine()
        {
            isPlaying = true;
            LockMovement();

            if (voice == null || narrationClips == null || narrationClips.Length == 0)
            {
                Debug.LogWarning("登录旁白未配置音频片段，已解除移动锁定。", this);
                FinishNarration();
                yield break;
            }

            if (subtitle == null)
                subtitle = FindSubtitlePlayer();

            voice.Stop();

            // 逐段播：AudioSource 只认「当前 clip」，预先 schedule 多段会排到空 clip 上，
            // 结果一段都听不到（isPlaying 恒 false，移动锁也会被瞬间解开）。
            for (int i = 0; i < narrationClips.Length; i++)
            {
                AudioClip clip = narrationClips[i];
                if (clip == null) continue;

                voice.clip = clip;
                voice.time = 0f;
                double startTime = AudioSettings.dspTime + 0.05;
                voice.PlayScheduled(startTime);

                ShowSubtitle(TextAt(i));

                // 正常设备按 dsp 时钟等；没有音频设备时按片段时长兜底，避免字幕/锁屏一闪而过。
                float elapsed = 0f;
                float guard = clip.length + 0.15f;
                while (elapsed < guard ||
                       (AudioSettings.dspTime < startTime + clip.length && voice.isPlaying))
                {
                    elapsed += Time.unscaledDeltaTime;
                    yield return null;
                }

                HideSubtitle();
            }

            voice.Stop();
            FinishNarration();
        }

        private string TextAt(int index)
        {
            if (narrationTexts == null || index < 0 || index >= narrationTexts.Length) return null;
            return narrationTexts[index];
        }

        private CustomXR.Interactions.SubtitlePlayer FindSubtitlePlayer()
        {
            var cam = Camera.main;
            if (cam != null)
            {
                var onCam = cam.GetComponentInChildren<CustomXR.Interactions.SubtitlePlayer>(true);
                if (onCam != null) return onCam;
            }

            return FindFirstObjectByType<CustomXR.Interactions.SubtitlePlayer>(FindObjectsInactive.Include);
        }

        private void ShowSubtitle(string text)
        {
            if (subtitle == null || string.IsNullOrEmpty(text)) return;
            subtitle.ShowLine(text);
        }

        private void HideSubtitle()
        {
            if (subtitle != null) subtitle.HideLine();
        }

        private void LockMovement()
        {
            if (movementLocked) return;
            movementLocked = true;
            disabledProviders.Clear();

            LocomotionProvider[] providers = FindObjectsByType<LocomotionProvider>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);

            foreach (LocomotionProvider provider in providers)
            {
                if (provider == null || provider == this) continue;

                // 保留重力，避免锁定期间玩家悬空或穿过地面。
                if (provider is GravityProvider) continue;

                if (!provider.enabled) continue;
                disabledProviders.Add(provider);
                provider.enabled = false;
            }
        }

        private void UnlockMovement()
        {
            if (!movementLocked) return;

            foreach (LocomotionProvider provider in disabledProviders)
            {
                if (provider != null)
                    provider.enabled = true;
            }

            disabledProviders.Clear();
            movementLocked = false;
        }

        private void FinishNarration()
        {
            isPlaying = false;
            finished = true;
            playRoutine = null;
            UnlockMovement();
            NarrationFinished?.Invoke();
            Debug.Log("登录旁白播放完成，已恢复玩家移动。", this);
        }

        private void OnDisable()
        {
            if (playRoutine != null)
            {
                StopCoroutine(playRoutine);
                playRoutine = null;
            }

            if (voice != null)
                voice.Stop();

            HideSubtitle();
            isPlaying = false;
            // 被禁用说明这次开场旁白不会再播了，放行后续旁白，避免它被永久挡住。
            finished = true;
            UnlockMovement();
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
        }

        [ContextMenu("Debug 重新播放登录旁白")]
        private void DebugReplay()
        {
            hasPlayed = false;
            OnPlayerLoggedIn();
        }
    }
}
