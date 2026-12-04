using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 船夫的动作调度：把 <see cref="PuqiaoIntroFlow"/> 的流程节点翻译成 Animator 的触发参数。
    ///
    /// 四个动作（`Puqiao/Animations/AC_Chuanfu.controller`）：
    /// - `Idle`     —— 默认状态，循环。没触发事件之前就是它在播（Breathing Idle，8.83 s）
    /// - `Dismiss`  —— 摆手让人别过来（CF_1「莫再往前走了」），播完自动回 Idle
    /// - `Point`    —— 跪着指（Kneeling Pointing），镜头升空指挥船时播，**停在末帧**保持指点姿势
    /// - `Wave`     —— 招手（Waving），循环，叫玩家来铺桥板
    ///
    /// 为什么单独一层：流程脚本不该关心 Animator 的参数名，也不知道角色身上有没有 Animator
    /// （占位阶段只有一颗胶囊）。所有方法在缺少 Animator 时都是空操作，流程照跑不误。
    /// </summary>
    [DisallowMultipleComponent]
    public class PuqiaoChuanfuAnimator : MonoBehaviour
    {
        [Tooltip("留空则从子物体里找（模型预制体变体 Chuanfu_Body 上挂着 Animator）")]
        [SerializeField] Animator animator;

        [Header("参数名（和 AC_Chuanfu 里一致）")]
        [SerializeField] string idleParam = "Back";
        [SerializeField] string dismissParam = "Dismiss";
        [SerializeField] string pointParam = "Point";
        [SerializeField] string waveParam = "Wave";

        /// <summary>场景里能不能真的播动作（没模型时为 false）。</summary>
        public bool HasAnimator => animator != null && animator.runtimeAnimatorController != null;

        void Awake()
        {
            Resolve();
        }

        void Resolve()
        {
            if (animator == null) animator = GetComponentInChildren<Animator>(true);
            if (animator == null && transform.parent != null) animator = transform.parent.GetComponentInChildren<Animator>(true);
        }

        /// <summary>回到待机（循环呼吸），也用于中断 Point / Wave。</summary>
        public void PlayIdle() => Set(idleParam);
        /// <summary>摆手：别往前走了。</summary>
        public void PlayDismiss() => Set(dismissParam);
        /// <summary>跪指：指挥船开合。</summary>
        public void PlayPoint() => Set(pointParam);
        /// <summary>招手：叫玩家来铺板。</summary>
        public void PlayWave() => Set(waveParam);

        void Set(string param)
        {
            if (animator == null) Resolve();
            if (animator == null || animator.runtimeAnimatorController == null) return;
            if (string.IsNullOrEmpty(param)) return;
            animator.SetTrigger(param);
        }

        // ---------------- 调试 ----------------

        [ContextMenu("Debug 待机")]
        void DebugIdle() => PlayIdle();

        [ContextMenu("Debug 摆手")]
        void DebugDismiss() => PlayDismiss();

        [ContextMenu("Debug 跪指")]
        void DebugPoint() => PlayPoint();

        [ContextMenu("Debug 招手")]
        void DebugWave() => PlayWave();
    }
}
