using System.Collections;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 保证「被拿起来的物体」松手后真的会掉下来，而不是僵在半空。
    ///
    /// 挂着（kinematic）的物体被抓起来时，XRGrabInteractable 会把「抓到那一刻的 kinematic 状态」记下来，
    /// 松手时原样还原 —— 于是它又变回 kinematic，停在原地不动。
    /// 更麻烦的是这个还原发生在 selectExited 事件之后（XRGrabInteractable.OnSelectExiting 里先抛事件、再 Drop），
    /// 所以直接在事件里改 isKinematic 会被它覆盖掉。
    ///
    /// 这里改成等到帧末（所有 LateUpdate、所有 Drop 逻辑都跑完）再改，才真正生效。
    /// 如果物体上有 <see cref="WaistHolster"/> 且它没打算放手，就交给它处理，避免两边打架。
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    [DisallowMultipleComponent]
    public class HeldPhysicsReset : MonoBehaviour
    {
        [SerializeField] XRGrabInteractable grab;

        Rigidbody body;
        Coroutine pending;

        void Awake()
        {
            body = GetComponent<Rigidbody>();
            if (grab == null) grab = GetComponent<XRGrabInteractable>();
        }

        void OnEnable()
        {
            if (grab != null) grab.selectExited.AddListener(OnSelectExited);
        }

        void OnDisable()
        {
            if (grab != null) grab.selectExited.RemoveListener(OnSelectExited);
            if (pending != null)
            {
                StopCoroutine(pending);
                pending = null;
            }
        }

        void OnSelectExited(SelectExitEventArgs args)
        {
            if (body == null) return;
            if (pending != null) StopCoroutine(pending);
            pending = StartCoroutine(RestoreAtEndOfFrame());
        }

        IEnumerator RestoreAtEndOfFrame()
        {
            yield return new WaitForEndOfFrame();
            pending = null;

            if (grab != null && grab.isSelected) yield break;             // 又抓上了，别动

            // WaistHolster 是运行时挂上去的，Awake 里取不到，这里现查
            var holster = GetComponent<WaistHolster>();
            if (holster != null && !holster.IsFree) yield break;           // 正要吸回腰间，交给它

            body.isKinematic = false;
            body.useGravity = true;
            body.interpolation = RigidbodyInterpolation.Interpolate;
        }
    }
}
