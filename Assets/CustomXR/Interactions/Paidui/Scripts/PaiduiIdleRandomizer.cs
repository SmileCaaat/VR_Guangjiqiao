using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 排队人物的「待机随机」：在自己的动作集合里不停随机轮换。
    ///
    /// 每个人物一份 AnimatorController（只装自己的 2~3 个动作），本脚本不关心动作是哪几个，
    /// 直接读 controller 里的 clip 列表来选：
    ///
    /// - 开局先随机播一个，同时给一个随机延迟，避免一条队的人同时抬手
    /// - 每个动作至少播完「clip 长度 × holdScale」，再随机多停一会儿才换下一个
    /// - 换的时候排除当前动作，所以不会出现「重播同一个动作」卡在末帧的问题
    ///   （Animator 里 CrossFade 到自己只会重置计时器，姿势会僵住）
    ///
    /// 只切 state，不碰位置/根运动：这些人都是原地待机动作，不需要 root motion。
    /// </summary>
    [DisallowMultipleComponent]
    public class PaiduiIdleRandomizer : MonoBehaviour
    {
        [Tooltip("人物模型上的 Animator（留空则从子物体里找）")]
        [SerializeField] Animator animator;

        [Tooltip("要轮换的 state 名；留空 = 用 controller 里的全部 state")]
        [SerializeField] string[] states;

        [Tooltip("切换时的交叉淡入时长（秒）")]
        [SerializeField] float crossFade = 0.25f;

        [Header("节奏")]
        [Tooltip("一个动作至少播到 clip 长度的多少倍才允许换（1 = 播完一遍）")]
        [SerializeField] float holdScaleMin = 0.9f;
        [SerializeField] float holdScaleMax = 1.4f;
        [Tooltip("播够之后再随机多停几秒才换下一个")]
        [SerializeField] float extraGapMin = 0.2f;
        [SerializeField] float extraGapMax = 1.6f;
        [Tooltip("开局最多等这么久再开始（秒），用来把一条队的人错开")]
        [SerializeField] float startJitter = 1.2f;

        readonly List<string> pool = new List<string>();
        readonly Dictionary<string, float> clipLength = new Dictionary<string, float>();

        string current;
        Coroutine routine;

        void Awake()
        {
            if (animator == null) animator = GetComponentInChildren<Animator>(true);
            BuildPool();
        }

        void OnEnable()
        {
            if (routine == null) routine = StartCoroutine(RunLoop());
        }

        void OnDisable()
        {
            if (routine != null) { StopCoroutine(routine); routine = null; }
        }

        /// <summary>收集可用的 state 名和各自的 clip 长度。</summary>
        void BuildPool()
        {
            pool.Clear();
            clipLength.Clear();

            if (animator == null || animator.runtimeAnimatorController == null) return;

            foreach (var c in animator.runtimeAnimatorController.animationClips)
            {
                if (c == null) continue;
                if (!clipLength.ContainsKey(c.name)) clipLength[c.name] = c.length;
            }

            if (states != null && states.Length > 0)
            {
                foreach (var s in states)
                    if (!string.IsNullOrEmpty(s) && clipLength.ContainsKey(s)) pool.Add(s);
            }

            if (pool.Count == 0)
                foreach (var kv in clipLength) pool.Add(kv.Key);
        }

        IEnumerator RunLoop()
        {
            if (pool.Count == 0) yield break;

            if (startJitter > 0f) yield return new WaitForSeconds(Random.Range(0f, startJitter));

            PlayRandom(instant: true);

            while (true)
            {
                float len = clipLength.ContainsKey(current) ? clipLength[current] : 3f;
                float hold = len * Random.Range(holdScaleMin, Mathf.Max(holdScaleMin, holdScaleMax));
                hold += Random.Range(extraGapMin, Mathf.Max(extraGapMin, extraGapMax));

                yield return new WaitForSeconds(hold);

                PlayRandom(instant: false);
            }
        }

        void PlayRandom(bool instant)
        {
            if (pool.Count == 0) return;

            string next = current;
            if (pool.Count == 1)
            {
                next = pool[0];
            }
            else
            {
                for (int guard = 0; guard < 12 && next == current; guard++)
                    next = pool[Random.Range(0, pool.Count)];
                if (next == current) next = pool[(pool.IndexOf(current) + 1) % pool.Count];
            }

            current = next;

            if (instant || crossFade <= 0f) animator.Play(next, 0, 0f);
            else animator.CrossFadeInFixedTime(next, crossFade, 0, 0f);
        }

        // ---------------- 调试 ----------------

        [ContextMenu("Debug 换一个动作")]
        void DebugNext() => PlayRandom(instant: false);

        [ContextMenu("Debug 打印动作池")]
        void DebugPool()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("[Paidui] " + name + " 共 " + pool.Count + " 个动作：");
            foreach (var s in pool)
                sb.AppendLine("  " + s + "  " + (clipLength.ContainsKey(s) ? clipLength[s].ToString("F2") + "s" : "?"));
            Debug.Log(sb.ToString(), this);
        }
    }
}
