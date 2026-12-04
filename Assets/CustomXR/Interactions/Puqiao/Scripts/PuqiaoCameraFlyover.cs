using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 浮桥讲解用的「俯视全景」镜头。
    ///
    /// 做法是把 XR Origin 整体平滑搬到浮桥正上方、并把俯仰压到接近垂直向下，
    /// 播完讲解再原路搬回来。VR 里移动整个 Origin（而不是相机本地位置）才不会和
    /// 头显的位姿跟踪打架，头只要不乱动，画面构图基本就是你给的那张俯视图。
    ///
    /// 飞行期间必须关掉 Locomotion 和 CharacterController：
    /// 摇杆移动 / 重力 / 跳跃都会在协程插值之外再改一次位置，不关就会出现"飞到一半被拽回地面"。
    ///
    /// 俯视期间可以把桥板组 / 缺口提示 / 板槽临时藏起来（<see cref="hideDuringOverview"/>），
    /// 但**回程一定会恢复**：这几个容器一旦没恢复，铺板事件（抓取、缺口提示、铺满判定）就全废了。
    /// 所以恢复逻辑放在飞行结束之后统一执行，并且重复调用也无害。
    /// </summary>
    [DisallowMultipleComponent]
    public class PuqiaoCameraFlyover : MonoBehaviour
    {
        [Header("绑定")]
        [Tooltip("要搬动的根节点，一般是 XR Origin (XR Rig)")]
        [SerializeField] Transform rig;
        [Tooltip("飞行期间要临时关掉的移动组（XR Origin/Locomotion）")]
        [SerializeField] GameObject locomotion;
        [SerializeField] CharacterController controller;

        [Header("取景机位")]
        [Tooltip("场景里摆好的取景相机（TmpShotCam）。指定后镜头直接飞到它的世界位姿，" +
                 "下面按取景范围算的高度/俯仰全部失效；留空才走自动俯视那套")]
        [SerializeField] Transform shotCam;
        [Tooltip("把参考机位上的 Camera 组件关掉，免得它自己也渲染一帧盖在眼镜里")]
        [SerializeField] bool muteShotCamera = true;

        [Header("俯视参数（未指定取景机位时生效）")]
        [Tooltip("俯视目标点（世界坐标），留空自动取桥体包围盒中心")]
        [SerializeField] bool autoFromBridge = true;
        [SerializeField] Transform bridgeRoot;
        [Tooltip("相机离桥面的高度（米）。autoHeight 关掉时才直接用这个值")]
        [SerializeField] float height = 21f;
        [Tooltip("按取景范围自动算高度（跟着头显 FOV 走，桥长方向刚好占满画面）")]
        [SerializeField] bool autoHeight = true;
        [Tooltip("自动取景时要覆盖的长度（沿桥长，米）")]
        [SerializeField] float frameLength = 42f;
        [Tooltip("自动取景时要覆盖的宽度（米）")]
        [SerializeField] float frameWidth = 26f;
        [Tooltip("估算画面纵视角用的 FOV；头显实际 FOV 拿得到时会用实际的")]
        [SerializeField] float assumeFov = 90f;
        [Tooltip("俯仰角，90 为正下方俯视")]
        [Range(45f, 90f)][SerializeField] float pitch = 88f;
        [Tooltip("俯视时把桥的长边摆成画面竖直方向（关掉则沿用玩家当前朝向）")]
        [SerializeField] bool faceAlongBridge = true;
        [Tooltip("升降时长（秒）")]
        [SerializeField] float duration = 0.9f;

        [Header("俯视期间临时隐藏")]
        [Tooltip("留空自动收集 CHUANBAN / PlankGhosts / PlankSockets；回程必定恢复")]
        [SerializeField] GameObject[] hideDuringOverview;
        [Tooltip("回程后把这些容器重新打开（关掉会导致铺板事件失效，不建议关）")]
        [SerializeField] bool restoreOnReturn = true;

        Vector3 homePos;
        Quaternion homeRot;
        bool hasHome;
        bool isOverview;

        readonly List<GameObject> hidden = new List<GameObject>();

        public bool IsOverview => isOverview;
        /// <summary>当前被俯视流程藏起来的容器数量（调试用）</summary>
        public int HiddenCount => hidden.Count;

        void Awake()
        {
            if (rig == null)
            {
                var origin = GameObject.Find("XR Origin (XR Rig)");
                if (origin != null) rig = origin.transform;
            }
            if (rig == null) rig = transform;
            if (locomotion == null) locomotion = GameObject.Find("XR Origin (XR Rig)/Locomotion");
            if (controller == null) controller = rig.GetComponent<CharacterController>();
            if (bridgeRoot == null)
            {
                var fuqiao = GameObject.Find("Guangjiqiao/FUQIAO");
                if (fuqiao != null) bridgeRoot = fuqiao.transform;
            }
            if (hideDuringOverview == null || hideDuringOverview.Length == 0)
                hideDuringOverview = AutoCollectContainers();

            // 取景机位没在 Inspector 里接上时，按名字兜一次（场景里叫 TmpShotCam）
            if (shotCam == null)
            {
                var shot = GameObject.Find("TmpShotCam");
                if (shot != null) shotCam = shot.transform;
            }

            // 它只是个"取景参考"，自己渲染一帧会盖在眼镜画面上，所以开机就关掉
            if (shotCam != null && muteShotCamera)
            {
                var sc = shotCam.GetComponent<Camera>();
                if (sc != null) sc.enabled = false;
            }
        }

        /// <summary>没手动配置时，按约定路径找桥板组 / 缺口提示 / 板槽三个容器。</summary>
        static GameObject[] AutoCollectContainers()
        {
            string[] paths =
            {
                "Guangjiqiao/FUQIAO/CHUANBAN",
                "Guangjiqiao/FUQIAO/PlankGhosts",
                "Guangjiqiao/FUQIAO/PlankSockets",
            };
            var list = new List<GameObject>();
            foreach (var p in paths)
            {
                var go = GameObject.Find(p);
                if (go != null) list.Add(go);
            }
            return list.ToArray();
        }

    /// <summary>升到取景机位（或自动俯视点），见 <see cref="FlyToOverview"/>。</summary>
    public IEnumerator FlyToOverview()
        {
            if (rig == null) yield break;

            if (!hasHome)
            {
                homePos = rig.position;
                homeRot = rig.rotation;
                hasHome = true;
            }

            float yaw = faceAlongBridge ? 0f : homeRot.eulerAngles.y;

            // 相机相对 XR Origin 的偏移可能有几十米（XR 跟踪的初始位姿离 rig 原点很远），
            // 直接给 rig 设坐标会让旋转把它放大成离谱的位置。
            // 所以先定"相机最终要在哪/朝哪"，再按这个位姿反推 rig 该在哪。
            // 同时把玩家当时头部自身的旋转也抵消掉，否则他扭头看别处时构图就歪了。
            Vector3 camLocal = new Vector3(0f, 1.65f, 0f);
            Quaternion camLocalRot = Quaternion.identity;
            var cam = Camera.main;
            if (cam != null)
            {
                camLocal = rig.InverseTransformPoint(cam.transform.position);
                camLocalRot = Quaternion.Inverse(rig.rotation) * cam.transform.rotation;
            }

            Vector3 camTarget;
            Quaternion camRot;

            if (shotCam != null)
            {
                // 用场景里摆好的取景机位（TmpShotCam）当镜头落点。
                // 每次起飞都现读，改了机位不用重新调参数。
                camTarget = shotCam.position;
                camRot = shotCam.rotation;
            }
            else
            {
                camTarget = BridgeCenter() + Vector3.up * HeightForView();
                camRot = Quaternion.Euler(pitch, yaw, 0f);
            }

            // 注意顺序：先把机位算完（包围盒里含 CHUANBAN 这些还要用的渲染体），再藏东西。
            // 必须是「先定 rig 的旋转，再用它把相机推到落点」——反过来用相机旋转代替 rig 旋转，
            // 在抵消了头部朝向之后落点会偏出几十上百米。
            Quaternion rigRot = camRot * Quaternion.Inverse(camLocalRot);
            Vector3 rigTarget = camTarget - rigRot * camLocal;

            HideContainers();
            yield return Fly(rigTarget, rigRot);
            isOverview = true;
        }

        /// <summary>
        /// 回到飞行前记录的玩家视角。
        /// <paramref name="restore"/> 为 false 时**落回不放出**桥板组/缺口/板槽，
        /// 留给调用方等合桥完成后再调 <see cref="RestoreContainers"/> ——
        /// 否则船还没归位，桥板就先浮在水面上了。
        /// </summary>
        public IEnumerator FlyBack(bool restore = true)
        {
            if (rig == null || !hasHome) { if (restore) RestoreContainers(); yield break; }
            yield return Fly(homePos, homeRot);

            // 落回地面才把摇杆/重力/胶囊还回去，飞行途中必须一直关着
            SetLocomotionEnabled(true);
            isOverview = false;

            // 无论飞行有没有被打断，回来都要把桥板组/提示体放回去，
            // 否则铺板（抓取、缺口提示、铺满判定）整条链都会哑掉。
            // 需要等合桥的场合传 restore=false，由调用方在合桥结束后补 RestoreContainers()。
            if (restore) RestoreContainers();
        }

        /// <summary>不做动画，直接把玩家送回原位（流程被打断时收尾用）。</summary>
        public void SnapBack()
        {
            if (rig == null || !hasHome) { RestoreContainers(); return; }
            rig.position = homePos;
            rig.rotation = homeRot;
            SetLocomotionEnabled(true);
            isOverview = false;
            RestoreContainers();
        }

        // ---------------- 高度 / 取景 ----------------

        /// <summary>
        /// 俯视高度：按画面纵/横视角把 <see cref="frameLength"/> / <see cref="frameWidth"/> 装进画面。
        /// 头显的 FOV 比编辑器默认的 60° 大得多，用实际值算才能得到"整座桥都在画面里"的高度。
        /// </summary>
        public float HeightForView()
        {
            if (!autoHeight) return Mathf.Max(2f, height);

            // XR 下 Camera.fieldOfView 经常还停留在编辑器序列化的 60°，跟头显实际视角对不上，
            // 所以统一用 assumeFov（PICO / Quest 竖直视角约 90°）来算，编辑器里和头显里看到的一致。
            float vfov = assumeFov > 1f ? assumeFov : 90f;
            float aspect = 1f;

            var cam = Camera.main;
            if (cam != null && cam.aspect > 0.1f) aspect = Mathf.Max(0.35f, cam.aspect);

            float vTan = Mathf.Tan(vfov * 0.5f * Mathf.Deg2Rad);
            float hTan = vTan * aspect;

            float hv = (frameLength * 0.5f) / Mathf.Max(0.05f, vTan);
            float hh = (frameWidth * 0.5f) / Mathf.Max(0.05f, hTan);

            return Mathf.Clamp(Mathf.Max(hv, hh, height), 6f, 80f);
        }

        Vector3 BridgeCenter()
        {
            Vector3 center = new Vector3(-2.98f, -0.72f, 7.30f);
            if (autoFromBridge && bridgeRoot != null)
            {
                var rends = bridgeRoot.GetComponentsInChildren<Renderer>(true);
                bool has = false;
                Bounds b = new Bounds(bridgeRoot.position, Vector3.zero);
                foreach (var r in rends)
                {
                    if (r == null || !r.enabled) continue;
                    if (!has) { b = r.bounds; has = true; }
                    else b.Encapsulate(r.bounds);
                }
                if (has) center = b.center;
            }
            return center;
        }

        // ---------------- 隐藏 / 恢复 ----------------

        void HideContainers()
        {
            if (hideDuringOverview == null) return;
            foreach (var go in hideDuringOverview)
            {
                if (go == null) continue;
                hidden.Add(go);
                go.SetActive(false);
            }
        }

        /// <summary>把俯视期间藏起来的容器放回去，并把铺板相关组件重新唤醒。</summary>
        public void RestoreContainers()
        {
            if (!restoreOnReturn)
            {
                hidden.Clear();
                return;
            }

            for (int i = 0; i < hidden.Count; i++)
            {
                var go = hidden[i];
                if (go != null) go.SetActive(true);
            }
            hidden.Clear();

            // 双保险：按约定路径再确保一遍（即使 hideDuringOverview 没配也不会漏）。
            foreach (var go in AutoCollectContainers())
            {
                if (go != null && !go.activeSelf) go.SetActive(true);
            }
        }

        IEnumerator Fly(Vector3 targetPos, Quaternion targetRot)
        {
            SetLocomotionEnabled(false);

            Vector3 p0 = rig.position;
            Quaternion r0 = rig.rotation;

            float t = 0f;
            while (t < 1f)
            {
                t = Mathf.Min(1f, t + Time.deltaTime / Mathf.Max(0.01f, duration));
                float e = Mathf.SmoothStep(0f, 1f, t);
                rig.position = Vector3.Lerp(p0, targetPos, e);
                rig.rotation = Quaternion.Slerp(r0, targetRot, e);
                yield return null;
            }

            rig.position = targetPos;
            rig.rotation = targetRot;
        }

        void SetLocomotionEnabled(bool on)
        {
            if (controller != null) controller.enabled = on;
            if (locomotion != null) locomotion.SetActive(on);
        }

        [ContextMenu("Debug 打印取景机位")]
        void DebugShotPose()
        {
            if (shotCam == null) { Debug.Log("[Flyover] 没指定取景机位，走自动俯视（高 " + HeightForView().ToString("F1") + " m）"); return; }
            Debug.Log(string.Format("[Flyover] 取景机位 {0}  pos={1}  euler={2}",
                shotCam.name, shotCam.position.ToString("F2"), shotCam.eulerAngles.ToString("F1")));
        }

        [ContextMenu("Debug 飞上去")]
        void DebugFly()
        {
            StopAllCoroutines();
            StartCoroutine(FlyToOverview());
        }

        [ContextMenu("Debug 飞回来")]
        void DebugBack()
        {
            StopAllCoroutines();
            StartCoroutine(FlyBack());
        }
    }
}
