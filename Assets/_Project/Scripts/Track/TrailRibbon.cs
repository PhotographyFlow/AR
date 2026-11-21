using UnityEngine;

namespace GhostLap
{
    /// <summary>Comet trail behind a moving ghost car — a fading neon ribbon mesh regenerated each frame.</summary>
    [RequireComponent(typeof(GhostCar))]
    public class TrailRibbon : MonoBehaviour
    {
        public Material material;
        public float lengthMeters = 45f;
        public float widthStart = 1.6f;
        public float widthEnd = 0.05f;
        public int segments = 40;
        [Range(0f, 1f)] public float trailFade = 1f;

        GhostCar car;
        Mesh mesh;
        MeshFilter mf;
        MeshRenderer mr;
        readonly struct Pt { public readonly Vector3 p, t; public readonly float s; public Pt(Vector3 p, Vector3 t, float s) { this.p = p; this.t = t; this.s = s; } }
        readonly System.Collections.Generic.List<Pt> history = new System.Collections.Generic.List<Pt>();

        void Awake()
        {
            car = GetComponent<GhostCar>();
            mf = gameObject.AddComponent<MeshFilter>();
            mr = gameObject.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mesh = new Mesh();
            mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mf.sharedMesh = mesh;
        }

        void LateUpdate()
        {
            if (car == null || car.track == null) return;
            float tailS = car.arcS - lengthMeters;
            // the mesh hangs under the car: build verts in CAR-LOCAL space (track coords minus car origin)
            Vector3 origin = car.track.GetPosition(car.arcS);
            history.Clear();
            for (int i = 0; i <= segments; i++)
            {
                float s = Mathf.Lerp(tailS, car.arcS, i / (float)segments);
                history.Add(new Pt(car.track.GetPosition(s) + Vector3.up * 0.15f, car.track.GetTangent(s), s));
            }
            Vector3[] verts = new Vector3[(segments + 1) * 2];
            Vector2[] uvs = new Vector2[(segments + 1) * 2];
            int[] tris = new int[segments * 6];
            for (int i = 0; i <= segments; i++)
            {
                var pt = history[i];
                Vector3 side = Vector3.Cross(Vector3.up, pt.t).normalized;
                float f = i / (float)segments;          // 0 tail → 1 head
                float w = Mathf.Lerp(widthEnd, widthStart, f) * 0.5f;
                Vector3 local = pt.p - origin;
                verts[2 * i] = local - side * w;
                verts[2 * i + 1] = local + side * w;
                uvs[2 * i] = new Vector2(0f, f);
                uvs[2 * i + 1] = new Vector2(1f, f);
                if (i < segments)
                {
                    int b = 2 * i;
                    tris[6 * i] = b; tris[6 * i + 1] = b + 2; tris[6 * i + 2] = b + 1;
                    tris[6 * i + 3] = b + 1; tris[6 * i + 4] = b + 2; tris[6 * i + 5] = b + 3;
                }
            }
            mesh.Clear();
            mesh.vertices = verts; mesh.uv = uvs; mesh.triangles = tris;
            mesh.RecalculateBounds();
            if (mr != null && material != null)
                material.SetFloat("_Fade", trailFade);
        }
    }
}
