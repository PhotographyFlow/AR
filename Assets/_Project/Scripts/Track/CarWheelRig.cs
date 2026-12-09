using System.Collections.Generic;
using UnityEngine;

namespace GhostLap
{
    /// <summary>
    /// Runtime mesh splitter + animator for Häkkinen's #2 F3 model (`zizh_estonia_25`):
    /// extracts the steering wheel (submesh 18) and the 4 wheels (submeshes 6..9 partitioned
    /// by quadrant) into local pivots so wheels spin/steer and the steering wheel turns live.
    /// Never modifies source assets on disk.
    /// </summary>
    public class CarWheelRig : MonoBehaviour
    {
        const int WheelSubStart = 6;
        const int WheelSubCount = 4;      // 6: tire side, 7: rim details, 8: rim, 9: rim blur
        const int SteeringWheelSub = 18;  // 18_SWHEEL
        const float WheelRadiusMeters = 0.29f;
        const float MaxSteerDegrees = 28f;
        const float SteeringWheelRatio = 4.2f;

        // In Model local space (+X = right, -Y = car forward, +Z = car up), steering shaft runs
        // from front (-Y) up/back toward the driver (+Y, +Z).
        static readonly Vector3 SteeringShaftAxis = new Vector3(0f, 0.95f, 0.31f).normalized;

        bool _initialized;
        Transform _steerWheelPivot;
        Transform _flSteerPivot, _flSpinPivot;
        Transform _frSteerPivot, _frSpinPivot;
        Transform _rlSpinPivot, _rrSpinPivot;
        float _spinDeg;
        float _currentSteerDeg;

        public bool IsInitialized => _initialized;

        public bool Initialize(bool includeSteeringWheel = true)
        {
            if (_initialized) return true;

            var mf = GetComponent<MeshFilter>();
            var mr = GetComponent<MeshRenderer>();
            if (mf == null || mr == null || mf.sharedMesh == null) return false;

            Mesh src = mf.sharedMesh;
            if (src.subMeshCount <= SteeringWheelSub) return false;
            if (!src.isReadable)
            {
                Debug.LogWarning($"[CarWheelRig] Mesh '{src.name}' is not readable; Read/Write must be enabled.", this);
                return false;
            }

            Material[] srcMats = mr.sharedMaterials;
            Vector3[] verts = src.vertices;

            // Clone source mesh at runtime and strip animated submeshes from the body copy.
            Mesh bodyClone = Instantiate(src);
            bodyClone.name = src.name + " (body_runtime)";
            bodyClone.hideFlags = HideFlags.DontSave;

            // 1. Extract steering wheel (submesh 18) when needed (e.g., DriverMode)
            if (includeSteeringWheel)
            {
                int[] swTris = src.GetTriangles(SteeringWheelSub);
                if (swTris != null && swTris.Length >= 3)
                {
                    Vector3 swCenter = ComputeCenter(verts, swTris);
                    var swSubList = new List<int>[] { new List<int>(swTris) };
                    Material[] swMats;
                    Mesh swMesh = BuildPartMesh(src, swSubList, swCenter, srcMats, new[] { SteeringWheelSub }, out swMats);
                    _steerWheelPivot = CreatePartObject("SteeringWheelPivot", transform, swCenter, swMesh, swMats);
                    bodyClone.SetTriangles(System.Array.Empty<int>(), SteeringWheelSub);
                }
            }

            // 2. Partition wheel triangles (submeshes 6..9) into 4 quadrants:
            // FL (X < 0, Y < 0), FR (X >= 0, Y < 0), RL (X < 0, Y >= 0), RR (X >= 0, Y >= 0)
            var flSubs = new List<int>[WheelSubCount];
            var frSubs = new List<int>[WheelSubCount];
            var rlSubs = new List<int>[WheelSubCount];
            var rrSubs = new List<int>[WheelSubCount];
            for (int k = 0; k < WheelSubCount; k++)
            {
                flSubs[k] = new List<int>();
                frSubs[k] = new List<int>();
                rlSubs[k] = new List<int>();
                rrSubs[k] = new List<int>();
                int[] tris = src.GetTriangles(WheelSubStart + k);
                if (tris == null) continue;
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    int i0 = tris[i], i1 = tris[i + 1], i2 = tris[i + 2];
                    Vector3 c = (verts[i0] + verts[i1] + verts[i2]) / 3f;
                    List<int> bucket = c.y < 0f
                        ? (c.x < 0f ? flSubs[k] : frSubs[k])
                        : (c.x < 0f ? rlSubs[k] : rrSubs[k]);
                    bucket.Add(i0);
                    bucket.Add(i1);
                    bucket.Add(i2);
                }
                bodyClone.SetTriangles(System.Array.Empty<int>(), WheelSubStart + k);
            }

            int[] wheelSubIndices = { 6, 7, 8, 9 };
            CreateSteerWheel("Wheel_FL", flSubs, verts, src, srcMats, wheelSubIndices, out _flSteerPivot, out _flSpinPivot);
            CreateSteerWheel("Wheel_FR", frSubs, verts, src, srcMats, wheelSubIndices, out _frSteerPivot, out _frSpinPivot);
            _rlSpinPivot = CreateRearWheel("Wheel_RL", rlSubs, verts, src, srcMats, wheelSubIndices);
            _rrSpinPivot = CreateRearWheel("Wheel_RR", rrSubs, verts, src, srcMats, wheelSubIndices);

            mf.sharedMesh = bodyClone;
            _initialized = true;
            return true;
        }

        public void UpdateAnimation(float speedMs, float steerDeg, float dt, bool animateSteeringWheel = true)
        {
            if (!_initialized) return;

            if (Mathf.Abs(dt) > 1e-6f)
            {
                float omegaDeg = (speedMs / WheelRadiusMeters) * Mathf.Rad2Deg;
                _spinDeg = Mathf.Repeat(_spinDeg + omegaDeg * dt, 360f);
                float absDt = Mathf.Abs(dt);
                float targetSteer = Mathf.Clamp(steerDeg, -MaxSteerDegrees, MaxSteerDegrees);
                _currentSteerDeg = Mathf.Lerp(_currentSteerDeg, targetSteer, 1f - Mathf.Exp(-12f * absDt));
            }

            Quaternion spinRot = Quaternion.Euler(_spinDeg, 0f, 0f);
            Quaternion frontSteerRot = Quaternion.AngleAxis(_currentSteerDeg, Vector3.forward);

            if (_flSteerPivot != null) _flSteerPivot.localRotation = frontSteerRot;
            if (_frSteerPivot != null) _frSteerPivot.localRotation = frontSteerRot;
            if (_flSpinPivot != null) _flSpinPivot.localRotation = spinRot;
            if (_frSpinPivot != null) _frSpinPivot.localRotation = spinRot;
            if (_rlSpinPivot != null) _rlSpinPivot.localRotation = spinRot;
            if (_rrSpinPivot != null) _rrSpinPivot.localRotation = spinRot;
            if (_steerWheelPivot != null)
            {
                _steerWheelPivot.localRotation = animateSteeringWheel
                    ? Quaternion.AngleAxis(_currentSteerDeg * SteeringWheelRatio, SteeringShaftAxis)
                    : Quaternion.identity;
            }
        }

        public void ResetPose()
        {
            if (!_initialized) return;
            _currentSteerDeg = 0f;
            UpdateAnimation(0f, 0f, 0f);
        }

        void CreateSteerWheel(string baseName, List<int>[] subs, Vector3[] verts, Mesh src, Material[] srcMats,
                              int[] subIndices, out Transform steerPivot, out Transform spinPivot)
        {
            Vector3 center = ComputeCenter(verts, subs);
            var steerGo = new GameObject(baseName + "_Steer");
            steerGo.transform.SetParent(transform, false);
            steerGo.transform.localPosition = center;
            steerGo.transform.localRotation = Quaternion.identity;
            steerPivot = steerGo.transform;

            Mesh mesh = BuildPartMesh(src, subs, center, srcMats, subIndices, out Material[] mats);
            spinPivot = CreatePartObject(baseName + "_Spin", steerPivot, Vector3.zero, mesh, mats);
        }

        Transform CreateRearWheel(string baseName, List<int>[] subs, Vector3[] verts, Mesh src, Material[] srcMats, int[] subIndices)
        {
            Vector3 center = ComputeCenter(verts, subs);
            Mesh mesh = BuildPartMesh(src, subs, center, srcMats, subIndices, out Material[] mats);
            return CreatePartObject(baseName + "_Spin", transform, center, mesh, mats);
        }

        static Transform CreatePartObject(string name, Transform parent, Vector3 localPos, Mesh mesh, Material[] mats)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.identity;
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = mats;
            return go.transform;
        }

        static Vector3 ComputeCenter(Vector3[] verts, IList<int> tris)
        {
            if (tris == null || tris.Count == 0) return Vector3.zero;
            Bounds b = new Bounds(verts[tris[0]], Vector3.zero);
            for (int i = 1; i < tris.Count; i++) b.Encapsulate(verts[tris[i]]);
            return b.center;
        }

        static Vector3 ComputeCenter(Vector3[] verts, List<int>[] subLists)
        {
            Bounds b = default;
            bool hasAny = false;
            foreach (var list in subLists)
            {
                if (list == null) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    Vector3 v = verts[list[i]];
                    if (!hasAny) { b = new Bounds(v, Vector3.zero); hasAny = true; }
                    else b.Encapsulate(v);
                }
            }
            return hasAny ? b.center : Vector3.zero;
        }

        static Mesh BuildPartMesh(Mesh src, List<int>[] subLists, Vector3 pivotOffset,
                                  Material[] srcMats, int[] subIndices, out Material[] outMats)
        {
            Vector3[] srcV = src.vertices;
            Vector3[] srcN = src.normals;
            Vector4[] srcT = src.tangents;
            Vector2[] srcUv = src.uv;
            Vector2[] srcUv2 = src.uv2;
            Color32[] srcCol = src.colors32;

            bool hasN = srcN != null && srcN.Length == srcV.Length;
            bool hasT = srcT != null && srcT.Length == srcV.Length;
            bool hasUv = srcUv != null && srcUv.Length == srcV.Length;
            bool hasUv2 = srcUv2 != null && srcUv2.Length == srcV.Length;
            bool hasCol = srcCol != null && srcCol.Length == srcV.Length;

            var map = new Dictionary<int, int>();
            var newV = new List<Vector3>();
            var newN = hasN ? new List<Vector3>() : null;
            var newT = hasT ? new List<Vector4>() : null;
            var newUv = hasUv ? new List<Vector2>() : null;
            var newUv2 = hasUv2 ? new List<Vector2>() : null;
            var newCol = hasCol ? new List<Color32>() : null;

            var validSubs = new List<int[]>();
            var matList = new List<Material>();

            for (int s = 0; s < subLists.Length; s++)
            {
                List<int> tris = subLists[s];
                if (tris == null || tris.Count < 3) continue;
                var remapped = new int[tris.Count];
                for (int i = 0; i < tris.Count; i++)
                {
                    int oldIdx = tris[i];
                    if (!map.TryGetValue(oldIdx, out int newIdx))
                    {
                        newIdx = newV.Count;
                        map[oldIdx] = newIdx;
                        newV.Add(srcV[oldIdx] - pivotOffset);
                        if (hasN) newN.Add(srcN[oldIdx]);
                        if (hasT) newT.Add(srcT[oldIdx]);
                        if (hasUv) newUv.Add(srcUv[oldIdx]);
                        if (hasUv2) newUv2.Add(srcUv2[oldIdx]);
                        if (hasCol) newCol.Add(srcCol[oldIdx]);
                    }
                    remapped[i] = newIdx;
                }
                validSubs.Add(remapped);
                int srcIdx = subIndices[s];
                matList.Add(srcMats != null && srcIdx < srcMats.Length ? srcMats[srcIdx] : null);
            }

            var mesh = new Mesh { name = src.name + "_part", hideFlags = HideFlags.DontSave };
            if (newV.Count > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(newV);
            if (hasN) mesh.SetNormals(newN);
            if (hasT) mesh.SetTangents(newT);
            if (hasUv) mesh.SetUVs(0, newUv);
            if (hasUv2) mesh.SetUVs(1, newUv2);
            if (hasCol) mesh.SetColors(newCol);
            mesh.subMeshCount = validSubs.Count;
            for (int s = 0; s < validSubs.Count; s++)
                mesh.SetTriangles(validSubs[s], s);
            mesh.RecalculateBounds();
            outMats = matList.ToArray();
            return mesh;
        }
    }
}
