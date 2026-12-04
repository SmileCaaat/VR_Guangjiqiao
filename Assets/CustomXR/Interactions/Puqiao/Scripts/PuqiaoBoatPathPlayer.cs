using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 离线烘焙轨迹的**运行时回放器**。
    ///
    /// 和 <see cref="PuqiaoBoatChoreography"/> 的分工：
    /// 那个是运行时算路（NavMesh + 避碰），行为依赖帧率，同样的输入跑两次结果不一样；
    /// 这个只做一件事——把 <c>BoatPathData.json</c> 里已经算好的关键帧按时间插值出来，
    /// 写进每条船的 localPosition / localRotation。零决策、零物理，所以完全可复现。
    ///
    /// 数据来源：菜单 <c>Tools/CustomXR/浮桥/船只/烘焙船只轨迹（离线求解）</c>。
    /// 关键帧存的是**世界**位姿，这里回放时用父节点的逆变换转回 local，
    /// 这样即使分组被整体平移/缩放，回放位置依然对得上。
    /// </summary>
    [DisallowMultipleComponent]
    public class PuqiaoBoatPathPlayer : MonoBehaviour
    {
        // ---------------- 数据结构（字段名必须与 JSON 完全一致，JsonUtility 靠名字匹配）----------------

        [Serializable]
        public class Key
        {
            public float t;
            public float x, y, z;
            public float yaw;
        }

        [Serializable]
        public class Boat
        {
            public string group;
            public string name;
            public int dupIndex;
            public float hr, hf;
            public float or, of;
            public Key[] keys;
        }

        [Serializable]
        public class PathFile
        {
            public string builtAt;
            public int version;
            public float sampleDt;
            public float totalDuration;
            public float sailSpeed;
            public float turnSpeedDeg;
            public Boat[] boats;
        }

        // ---------------- Inspector ----------------

        [Tooltip("BoatPathData.json（烘焙产物）。拖 Assets/CustomXR/Interactions/Puqiao/Data/ 下那个文件进来。")]
        [SerializeField] TextAsset pathData;

        [Tooltip("回放期间关掉每艘船上的浮力脚本，否则它会在 LateUpdate 里覆盖我们写的 localPosition。")]
        [SerializeField] bool muteBuoyancy = true;

        [Tooltip("回放期间关掉 NavMesh 驱动（PuqiaoBoatMover / NavMeshAgent），避免两边抢 Transform。")]
        [SerializeField] bool muteNavDrivers = true;

        [Tooltip("找不到船时在控制台报出来，方便对名字。")]
        [SerializeField] bool verbose = true;

        // ---------------- 对外状态 ----------------

        public bool IsOpen { get; private set; }
        public bool IsPlaying { get; private set; }
        public float TotalDuration => total;
        public float PlanDuration => total;

        /// <summary>回放完这一遍的时刻（给流程判断忙不忙）。</summary>
        public float BusyUntil { get; private set; }

        // ---------------- 内部 ----------------

        class Track
        {
            public Transform tr;
            public Transform parent;
            public Key[] keys;
        }

        PathFile file;
        readonly List<Track> tracks = new List<Track>();
        float total;
        bool built;

        static readonly List<Behaviour> muted = new List<Behaviour>();

        void Awake()
        {
            // 不在这里 Build：Awake 时层级可能还没完全就绪，GameObject.Find 会找不到船。
            // 交给第一次真正用到的时候懒构建（见 Build 里的重试）。
        }

        // ---------------- 构建 ----------------

        bool Build()
        {
            // 只要手里还没有轨迹就重新建；建一次失败就再试一次（Awake 阶段层级可能没就绪）。
            if (tracks.Count > 0) return true;

            if (pathData == null)
            {
                Debug.LogError("[BoatPathPlayer] 没有指定 BoatPathData.json，无法回放。", this);
                return false;
            }

            file = JsonUtility.FromJson<PathFile>(pathData.text);
            if (file == null || file.boats == null || file.boats.Length == 0)
            {
                Debug.LogError("[BoatPathPlayer] 轨迹数据解析失败或没有船。", this);
                return false;
            }

            total = file.totalDuration;

            int missing = 0;
            foreach (var b in file.boats)
            {
                var tr = FindBoat(b.group, b.name, b.dupIndex);
                if (tr == null)
                {
                    missing++;
                    if (verbose)
                        Debug.LogWarning("[BoatPathPlayer] 找不到 " + b.group + "/" + b.name
                                         + " dup" + b.dupIndex + "，这条跳过。", this);
                    continue;
                }

                tracks.Add(new Track { tr = tr, parent = tr.parent, keys = b.keys });
            }

            if (verbose)
                Debug.Log("[BoatPathPlayer] 载入 " + tracks.Count + "/" + file.boats.Length
                          + " 条船的轨迹，总时长 " + total.ToString("F1") + " s，"
                          + "烘焙于 " + file.builtAt + (missing > 0 ? "（缺失 " + missing + "）" : ""), this);

            built = tracks.Count > 0;
            return built;
        }


        /// <summary>
        /// 按 group 路径 + 名字 + 同名第几个 定位船。
        /// 同名重复很常见（YUCHUAN1 里就有两个 Boat_03 (5)），所以必须靠序号，不能只按名字找。
        /// </summary>
        static Transform FindBoat(string groupPath, string name, int dupIndex)
        {
            var root = GameObject.Find(groupPath);
            if (root == null) return null;

            int seen = 0;
            foreach (Transform t in root.transform)
            {
                if (t.name != name) continue;
                seen++;
                if (seen == Mathf.Max(1, dupIndex)) return t;
            }
            return null;
        }

        // ---------------- 回放 ----------------

        public IEnumerator OpenRoutine(float rate = 1f) => Play(true, rate);

        public IEnumerator CloseRoutine(float rate = 1f) => Play(false, rate);

        IEnumerator Play(bool toOpen, float rate)
        {
            if (!Build()) yield break;

            if (rate <= 0.001f) rate = 1f;

            MuteDrivers(true);
            IsPlaying = true;
            BusyUntil = Time.time + total / rate + 0.1f;

            float dur = Mathf.Max(0.01f, total);

            if (toOpen)
            {
                // 开桥：0 → 末尾。起点先对齐一次，避免第一帧从「上次留下的位置」滑过去。
                ApplyAll(0f);
                for (float t = 0f; t < dur; t += Time.deltaTime * rate)
                {
                    ApplyAll(t);
                    yield return null;
                }
                ApplyAll(dur);
            }
            else
            {
                // 合桥：末尾 → 0，倒放同一批关键帧（位置和朝向都回退）。
                ApplyAll(dur);
                for (float t = dur; t > 0f; t -= Time.deltaTime * rate)
                {
                    ApplyAll(t);
                    yield return null;
                }
                ApplyAll(0f);
            }

            IsOpen = toOpen;
            IsPlaying = false;
        }

        /// <summary>不播动画，直接摆到开/合状态（流程开头保证初始位姿用）。</summary>
        public void SetInstant(bool open)
        {
            if (!Build()) return;
            ApplyAll(open ? total : 0f);
            IsOpen = open;
        }

        /// <summary>把整场摆到时间轴上的某一刻（调试 / 预览 / 复位用）。</summary>
        public void ApplyAll(float t)
        {
            if (!Build()) return;

            foreach (var tr in tracks)
            {
                if (tr.tr == null) continue;
                Sample(tr.keys, t, out Vector3 world, out float yaw);
                Apply(tr, world, yaw);
            }
        }

        void Apply(Track tr, Vector3 world, float yaw)
        {
            var p = tr.parent;
            var worldRot = Quaternion.Euler(0f, yaw, 0f);

            if (p == null)
            {
                tr.tr.position = world;
                tr.tr.rotation = worldRot;
                return;
            }

            tr.tr.localPosition = p.InverseTransformPoint(world);
            tr.tr.localRotation = Quaternion.Inverse(p.rotation) * worldRot;
        }

        /// <summary>关键帧线性插值（和编辑器里查重叠用的是同一套，结果一致）。</summary>
        static void Sample(Key[] ks, float t, out Vector3 p, out float yaw)
        {
            if (ks == null || ks.Length == 0) { p = Vector3.zero; yaw = 0f; return; }

            if (t <= ks[0].t) { p = P(ks[0]); yaw = ks[0].yaw; return; }

            var last = ks[ks.Length - 1];
            if (t >= last.t) { p = P(last); yaw = last.yaw; return; }

            for (int i = 1; i < ks.Length; i++)
            {
                if (t > ks[i].t) continue;

                var a = ks[i - 1];
                var b = ks[i];
                float span = b.t - a.t;
                float u = span <= 1e-5f ? 1f : (t - a.t) / span;

                p = Vector3.LerpUnclamped(P(a), P(b), u);
                yaw = a.yaw + (b.yaw - a.yaw) * u;   // 关键帧里 yaw 已经连续，直接线性拉
                return;
            }

            p = P(last);
            yaw = last.yaw;
        }

        static Vector3 P(Key k) => new Vector3(k.x, k.y, k.z);

        // ---------------- 静音其它驱动器 ----------------

        /// <summary>
        /// 烘焙轨迹是「唯一真相」，所以浮力起伏、NavMesh 驱动都必须让开，
        /// 否则它们在自己的 Update/LateUpdate 里写 Transform，和回放互相覆盖。
        /// </summary>
        void MuteDrivers(bool on)
        {
            if (on)
            {
                if (muted.Count > 0) return;
                foreach (var tr in tracks)
                {
                    if (tr.tr == null) continue;

                    if (muteBuoyancy)
                        foreach (var c in tr.tr.GetComponents<PuqiaoBoatBuoyancy>()) Mute(c);
                    if (muteNavDrivers)
                        foreach (var c in tr.tr.GetComponents<PuqiaoBoatMover>()) Mute(c);

                    if (muteNavDrivers)
                        foreach (var a in tr.tr.GetComponents<UnityEngine.AI.NavMeshAgent>())
                        {
                            a.enabled = false;
                            a.isStopped = true;
                        }
                }
            }
            else
            {
                foreach (var c in muted) if (c != null) c.enabled = true;
                muted.Clear();
            }
        }

        static void Mute(Behaviour c)
        {
            if (c == null || !c.enabled) return;
            c.enabled = false;
            muted.Add(c);
        }
    }
}
