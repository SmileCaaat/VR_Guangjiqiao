using TMPro;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 世界空间字幕：挂在跟随相机的 Canvas 上，按 AudioSource 的播放时间逐行显示。
    /// 时间轴以音频片段为基准，所以暂停/停止音频时字幕会自动跟随。
    /// </summary>
    [RequireComponent(typeof(CanvasGroup))]
    public class SubtitlePlayer : MonoBehaviour
    {
        [SerializeField] TMP_Text label;
        [SerializeField] CanvasGroup group;
        [SerializeField] float fadeSpeed = 8f;

        SubtitleLine[] lines;
        AudioSource source;
        float playTime;
        int shownIndex = -1;
        float targetAlpha;
        bool manual;      // 手动挡：由外部逐句 ShowLine/HideLine 驱动，不跟音频时间轴

        public bool IsShowing => lines != null && lines.Length > 0;

        void Reset()
        {
            group = GetComponent<CanvasGroup>();
        }

        void Awake()
        {
            if (group == null) group = GetComponent<CanvasGroup>();
            HideImmediate();
        }

        /// <summary>开始显示一组字幕，时间轴跟随 source 的播放进度。</summary>
        public void Play(SubtitleLine[] newLines, AudioSource audioSource)
        {
            manual = false;
            lines = newLines;
            source = audioSource;
            playTime = Time.time;
            shownIndex = -1;
            if (lines == null || lines.Length == 0)
            {
                HideImmediate();
                return;
            }
        }

        public void Stop()
        {
            manual = false;
            lines = null;
            source = null;
            shownIndex = -1;
            HideImmediate();
        }

        /// <summary>
        /// 手动挡：直接显示一句字幕，不依赖音频时间轴。
        /// 给「一句一个音频片段」的对话用（音频没声卡时 time 会瞬间跑完，跟时间轴走会闪没）。
        /// 传空串等于收起。
        /// </summary>
        public void ShowLine(string text)
        {
            manual = true;
            lines = null;
            source = null;
            shownIndex = -1;

            if (label != null) label.text = string.IsNullOrEmpty(text) ? string.Empty : text;
            targetAlpha = string.IsNullOrEmpty(text) ? 0f : 1f;
        }

        /// <summary>收起手动挡字幕（淡出，淡完再清文本）。</summary>
        public void HideLine()
        {
            manual = true;
            lines = null;
            source = null;
            targetAlpha = 0f;
        }

        void HideImmediate()
        {
            targetAlpha = 0f;
            if (group != null) group.alpha = 0f;
            if (label != null) label.text = string.Empty;
        }

        void Update()
        {
            if (group == null) return;

            if (manual)
            {
                group.alpha = Mathf.MoveTowards(group.alpha, targetAlpha, fadeSpeed * Time.deltaTime);
                if (targetAlpha <= 0f && group.alpha <= 0.001f && label != null) label.text = string.Empty;
                return;
            }

            if (lines != null && lines.Length > 0)
            {
                // 音频结束（或被外部停掉）后收尾，避免 playTime 归零导致字幕重播
                bool audioStopped = source != null && !source.isPlaying && Time.time - playTime > 0.15f;
                if (audioStopped) Stop();
                else
                {
                    float t = source != null ? source.time : Time.time - playTime;
                    int idx = IndexAt(t);
                    if (idx != shownIndex)
                    {
                        shownIndex = idx;
                        if (label != null) label.text = idx >= 0 ? lines[idx].text : string.Empty;
                    }
                    targetAlpha = idx >= 0 ? 1f : 0f;
                }
            }
            else targetAlpha = 0f;

            group.alpha = Mathf.MoveTowards(group.alpha, targetAlpha, fadeSpeed * Time.deltaTime);
        }

        /// <summary>找到当前应该显示的行：从本行 start 开始，一直持续到下一行 start。</summary>
        int IndexAt(float t)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                float nextStart = (i + 1 < lines.Length) ? lines[i + 1].start : float.MaxValue;
                if (t >= lines[i].start - 0.02f && t < nextStart - 0.02f) return i;
            }
            return -1;
        }
    }
}
