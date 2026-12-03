using System.Collections.Generic;
using UnityEngine;

namespace GhostLap
{
    /// <summary>
    /// 1990 Lisboa crash damage for one car: a burst of carbon/body shards, the wing that comes
    /// off (rear wing for Schumacher/CarA, front wing for Häkkinen/CarB), Häkkinen's collapsed
    /// suspension pose plus smoke/steam/short-circuit sparks, and a full reset path.
    ///
    /// The source car is ONE mesh with no independent wing children, so every wing look has a
    /// fallback: a standalone flying wing fragment is spawned at the tail/nose even when no
    /// named wing node exists. A named node, when the future prefab provides one, is hidden
    /// instead of (CarB front) or in addition to (CarA rear) the flying fragment.
    ///
    /// Timeline scrubbing: the pose is recomputed every call from the cached bind pose (never
    /// accumulated), and debris positions are an analytic ballistic + bounce function of
    /// <c>elapsedAfterImpact</c> (never stepped in Update), so scrubbing to any instant gives the
    /// same pose and debris scatter as live playback. ResetDamage restores the transform/wing
    /// nodes, kills debris and clears all particles, so rewinding below contact is clean.
    ///
    /// Rendering: all runtime materials come from project shaders (GhostLap/Hologram for debris,
    /// smoke and steam; GhostLap/NeonRibbon for sparks) which are also referenced by scene
    /// materials, so they survive player-build stripping and carry the SPI stereo macros.
    /// </summary>
    public class CarDamageVisual : MonoBehaviour
    {
        // ---- Timeline / pose tuning ---------------------------------------------------------
        const float CollapseSeconds = 0.25f;   // suspension-collapse ease-in
        const float CollapseRollDegrees = 7f;  // local roll
        const float CollapsePitchDegrees = 4f; // local pitch, nose-down
        const float CollapseDropMeters = 0.07f;
        const float MaxTimelineElapsed = 600f;

        // ---- Debris tuning ------------------------------------------------------------------
        const int ShardCount = 22;             // 18-24 required; +1 flying wing fragment
        const float DebrisGravity = 9.81f * 1.15f;
        const float BounceRestitution = 0.32f;
        const float SlideFriction = 2.2f;
        const uint SeedSchumacher = 0x53434833u; // "SCH3"
        const uint SeedHakkinen = 0x48414B32u;   // "HAK2"

        // Both cars' components are driven on the same contact frame; only one 22-shard burst
        // may be emitted for the event. ResetDamage deliberately does not touch this, so a
        // later replay re-crosses the contact on a new frame and bursts again.
        static int sLastShardBurstFrame = -1;

        static readonly Color ShardCarbon = new Color(0.055f, 0.06f, 0.065f);
        static readonly Color ShardWhite = new Color(0.90f, 0.90f, 0.86f);
        static readonly Color ShardGreen = new Color(0.10f, 0.62f, 0.28f);
        static readonly Color ShardRed = new Color(0.82f, 0.10f, 0.10f);
        static readonly Color SmokeTint = new Color(0.17f, 0.18f, 0.20f);
        static readonly Color SteamTint = new Color(0.82f, 0.88f, 0.94f);
        static readonly Color SparkTint = new Color(1f, 0.72f, 0.30f);

        // ---- Bound car ----------------------------------------------------------------------
        bool bound;
        bool isHakkinen;
        Transform modelRoot;
        bool hasBindPose;
        Vector3 bindLocalPos;
        Quaternion bindLocalRot;
        Vector3 bindLocalScale;

        Transform frontWingNode, rearWingNode;
        bool frontWingWasActive = true, rearWingWasActive = true;
        bool frontWingHidden, rearWingHidden;

        // ---- Built assets (lazy, once) ------------------------------------------------------
        bool built;
        Mesh shardMesh, wingMesh, puffMesh;
        Material[] shardMats;
        Material wingMat;
        Material smokeMat, steamMat, sparkMat;
        GameObject effectsRoot;
        ParticleSystem smoke, steam, noseSparks, scrapeSparks;

        // ---- Crash state --------------------------------------------------------------------
        bool impactTriggered;
        bool crashedState;
        bool dirty;
        Vector3 impactPos, impactDir;
        Vector3 cachedFront, cachedRear, cachedEngine, cachedSteam;
        float cachedGroundY;

        readonly List<Debris> debris = new List<Debris>(ShardCount + 1);
        GameObject poolRoot;
        GameObject[] shardPool;
        GameObject wingPool;

        /// <summary>One scattered shard. All motion is analytic so timeline scrubs are exact.</summary>
        struct Debris
        {
            public Transform t;
            public Vector3 p0, v0, pBounce, vSlide;
            public float tBounce, bounceVy, groundY, restY;
            public Vector3 spinAxis;
            public float spin0, spinSpeed;
            public Quaternion baseRot;
        }

        /// <summary>Small deterministic LCG: replaying a crash reproduces the same scatter.</summary>
        struct Lcg
        {
            uint state;
            public Lcg(uint seed) { state = seed == 0u ? 1u : seed; }
            public float Next01()
            {
                state = state * 1664525u + 1013904223u;
                return (state >> 8) * (1f / 16777216f);
            }
            public float Range(float a, float b) { return a + (b - a) * Next01(); }
            public Vector3 InsideUnitSphere()
            {
                float z = Range(-1f, 1f);
                float a = Range(0f, 6.2831853f);
                float r = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z));
                return new Vector3(r * Mathf.Cos(a), r * Mathf.Sin(a), z);
            }
        }

        // =====================================================================================
        // Public API
        // =====================================================================================

        /// <summary>Bind the car once. <paramref name="modelRoot"/> is the "Model" child under the
        /// CarA/CarB root; pass null to auto-find the first mesh child. Safe to call again with the
        /// same arguments (no-op) and resets cleanly when the model changes.</summary>
        public void BindCar(bool isHakkinenCarB, Transform modelRoot)
        {
            Transform resolved = modelRoot != null ? modelRoot : ResolveModelRoot();
            bool same = bound && resolved == this.modelRoot && isHakkinen == isHakkinenCarB;
            if (!same)
            {
                ResetDamage();                 // restore the old root before swapping
                isHakkinen = isHakkinenCarB;
                this.modelRoot = resolved;
                bound = true;
                CacheBindPose();
                CacheWingNodes();
                EnsureBuilt();
                CacheAnchors();
            }
            bound = true;
            EnsureBuilt();
        }

        /// <summary>Impact instant. Spawns the shard burst, the flying wing fragment and the
        /// car-specific extra effect. Repeated calls without ResetDamage are ignored.</summary>
        public void TriggerImpact(Vector3 impactWorldPos, Vector3 impactDirWorld)
        {
            AutoBindIfNeeded();
            EnsureBuilt();
            if (impactTriggered) return;
            CacheAnchors();

            Vector3 dir = impactDirWorld;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f || !IsFinite(dir)) dir = FlatForward();
            impactDir = dir.normalized;
            impactPos = IsFinite(impactWorldPos) ? impactWorldPos : EstimatedImpactPoint();

            impactTriggered = true;
            crashedState = true;
            dirty = true;

            SpawnShardsOnce(impactPos, impactDir);
            SpawnWingFragment();

            if (isHakkinen)
            {
                // Häkkinen: front wing separated, coolant/smoke, weak short-circuit sparks.
                HideWingNode(frontWingNode, ref frontWingWasActive, ref frontWingHidden);
                EnsurePlaying(smoke);
                EnsurePlaying(steam);
                EnsurePlaying(noseSparks);
            }
            else
            {
                // Schumacher: rear wing off, one short rear scrape burst.
                HideWingNode(rearWingNode, ref rearWingWasActive, ref rearWingHidden);
                PlayOneShot(scrapeSparks);
            }
        }

        /// <summary>Theater timeline hook, called every sampled frame. false = full reset.
        /// true = pose + debris for <paramref name="elapsedAfterImpact"/> seconds after contact,
        /// synthesized from scratch if the timeline was scrubbed straight into the aftermath.</summary>
        public void ApplyCrashVisual(bool crashed, float elapsedAfterImpact)
        {
            if (!crashed)
            {
                ResetDamage();
                return;
            }

            AutoBindIfNeeded();
            EnsureBuilt();
            if (!impactTriggered)
            {
                CacheAnchors();
                TriggerImpact(EstimatedImpactPoint(), FlatForward());
            }

            float elapsed = elapsedAfterImpact;
            if (!IsFinite(elapsed)) elapsed = 0f;
            elapsed = Mathf.Clamp(elapsed, 0f, MaxTimelineElapsed);

            crashedState = true;
            dirty = true;
            if (isHakkinen) ApplyCollapsePose(elapsed);
            else RestoreCollapsePose();   // Schumacher keeps driving flat; only the wing is lost
            UpdateDebris(elapsed);

            if (isHakkinen)
            {
                EnsurePlaying(smoke);
                EnsurePlaying(steam);
                EnsurePlaying(noseSparks);
            }
        }

        /// <summary>Restore bind pose + wing nodes, destroy all debris, clear every particle
        /// system. Rewinding below contact leaves no trace; replay can TriggerImpact again.</summary>
        public void ResetDamage()
        {
            if (!dirty && !impactTriggered && !crashedState && debris.Count == 0
                && !frontWingHidden && !rearWingHidden)
                return;

            RestoreCollapsePose();
            RestoreWingNodes();
            StopAndClear(smoke);
            StopAndClear(steam);
            StopAndClear(noseSparks);
            StopAndClear(scrapeSparks);
            ClearDebris();
            impactTriggered = false;
            crashedState = false;
            dirty = false;
        }

        void OnDestroy()
        {
            if (poolRoot != null)
            {
                Destroy(poolRoot);
                poolRoot = null;
            }
            debris.Clear();
        }

        // =====================================================================================
        // Bind / anchors / wing-node discovery
        // =====================================================================================

        void AutoBindIfNeeded()
        {
            if (bound) return;
            bound = true;
            modelRoot = ResolveModelRoot();
            CacheBindPose();
            CacheWingNodes();
            EnsureBuilt();
            CacheAnchors();
        }

        Transform ResolveModelRoot()
        {
            for (int i = 0; i < transform.childCount; i++)
            {
                Transform child = transform.GetChild(i);
                if (child == null) continue;
                if (child.name == "Model" ||
                    child.name.IndexOf("model", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return child;
            }
            // Attached directly to a mesh?
            if (GetComponent<MeshRenderer>() != null) return transform;
            MeshRenderer mr = GetComponentInChildren<MeshRenderer>(true);
            return mr != null ? mr.transform : null;
        }

        void CacheBindPose()
        {
            if (modelRoot == null) { hasBindPose = false; return; }
            bindLocalPos = modelRoot.localPosition;
            bindLocalRot = modelRoot.localRotation;
            bindLocalScale = modelRoot.localScale;
            hasBindPose = true;
        }

        /// <summary>Optional named wing/nose nodes. The current single mesh has none, which is a
        /// supported state; the flying fragment covers the visual loss either way.</summary>
        void CacheWingNodes()
        {
            frontWingNode = null;
            rearWingNode = null;
            frontWingHidden = false;
            rearWingHidden = false;
            if (modelRoot == null) return;

            Transform[] all = modelRoot.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || t == modelRoot) continue;
                string n = Normalize(t.name);
                if (n.Length == 0) continue;
                if (LooksLikeWheelOrSuspension(n)) continue;

                bool wing = Has(n, "wing") || Has(n, "spoiler") || Has(n, "flap") || Has(n, "aerofoil");
                bool nose = Has(n, "nose");
                bool front = Has(n, "front") || nose;
                bool rear = Has(n, "rear") || Has(n, "back") || Has(n, "tail") || Has(n, "drs");

                if (nose && frontWingNode == null) frontWingNode = t;
                else if (wing && front && frontWingNode == null) frontWingNode = t;
                else if (wing && rear && rearWingNode == null) rearWingNode = t;
            }
        }

        static bool LooksLikeWheelOrSuspension(string n)
        {
            return Has(n, "wheel") || Has(n, "tyre") || Has(n, "tire") || Has(n, "brake")
                || Has(n, "mirror") || Has(n, "steer") || Has(n, "susp") || Has(n, "axle")
                || Has(n, "driveshaft") || Has(n, "upright");
        }

        static bool Has(string haystack, string needle)
        {
            return haystack.IndexOf(needle, System.StringComparison.Ordinal) >= 0;
        }

        static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new System.Text.StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = char.ToLowerInvariant(s[i]);
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>World-space front/rear/engine/steam anchors from the current renderer bounds,
        /// stored as local positions under the component transform so the emitters follow the
        /// car. Called at bind and impact only (never per frame).</summary>
        void CacheAnchors()
        {
            Bounds b;
            TryGetModelBounds(out b);

            Transform anchor = modelRoot != null ? modelRoot : transform;
            Vector3 fwd = anchor.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-6f || !IsFinite(fwd)) fwd = transform.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.forward;
            fwd.Normalize();

            Vector3 e = b.extents;
            float halfLen = Mathf.Abs(e.x * fwd.x) + Mathf.Abs(e.y * fwd.y) + Mathf.Abs(e.z * fwd.z);
            halfLen = Mathf.Max(halfLen, 0.9f);
            Vector3 c = b.center;

            cachedFront = c + fwd * (halfLen * 0.92f) + Vector3.up * (e.y * 0.20f);
            cachedRear = c - fwd * (halfLen * 0.92f) + Vector3.up * (e.y * 0.30f);
            cachedEngine = c + fwd * (halfLen * 0.55f) + Vector3.up * (e.y * 0.45f);
            cachedSteam = c + fwd * (halfLen * 0.48f) + Vector3.up * (e.y * 0.85f);
            cachedGroundY = b.min.y;

            SetEmitterLocal(smoke, cachedEngine);
            SetEmitterLocal(steam, cachedSteam);
            SetEmitterLocal(noseSparks, cachedFront);
            SetEmitterLocal(scrapeSparks, cachedRear);
        }

        void SetEmitterLocal(ParticleSystem ps, Vector3 worldPos)
        {
            if (ps == null) return;
            ps.transform.localPosition = transform.InverseTransformPoint(worldPos);
        }

        bool TryGetModelBounds(out Bounds b)
        {
            Transform root = modelRoot != null ? modelRoot : transform;
            Renderer[] rends = root.GetComponentsInChildren<Renderer>(true);
            bool any = false;
            b = new Bounds(root.position, Vector3.zero);
            for (int i = 0; i < rends.Length; i++)
            {
                Renderer r = rends[i];
                if (r == null) continue;
                if (r is ParticleSystemRenderer || r is LineRenderer || r is TrailRenderer) continue;
                if (r.bounds.size.sqrMagnitude < 1e-8f) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            if (!any)
            {
                Vector3 p = root.position;
                b = new Bounds(p + Vector3.up * 0.5f, new Vector3(2f, 1f, 4.5f));
            }
            // Keep the frame sane even with degenerate/one-renderer bounds.
            Vector3 size = b.size;
            if (!IsFinite(size) || size.sqrMagnitude < 1e-6f)
            {
                Vector3 p = root.position;
                b = new Bounds(p + Vector3.up * 0.5f, new Vector3(2f, 1f, 4.5f));
            }
            return any;
        }

        Vector3 EstimatedImpactPoint()
        {
            if (IsFinite(cachedFront)) return cachedFront;
            return transform.position + FlatForward() * 1.6f + Vector3.up * 0.45f;
        }

        Vector3 FlatForward()
        {
            Vector3 f = (modelRoot != null ? modelRoot.forward : transform.forward);
            f.y = 0f;
            if (f.sqrMagnitude < 1e-6f || !IsFinite(f)) f = Vector3.forward;
            return f.normalized;
        }

        // =====================================================================================
        // Collapse pose (computed from the bind pose, never accumulated)
        // =====================================================================================

        void ApplyCollapsePose(float elapsed)
        {
            // Only Häkkinen's car sits down on a collapsed suspension; Schumacher stays level.
            if (!isHakkinen) return;
            if (modelRoot == null || !hasBindPose) return;
            float k = Mathf.Clamp01(elapsed / CollapseSeconds);
            k = k * k * (3f - 2f * k); // smoothstep ease-in over ~0.25 s
            modelRoot.localPosition = bindLocalPos + Vector3.down * (CollapseDropMeters * k);
            modelRoot.localRotation = bindLocalRot * Quaternion.Euler(
                CollapsePitchDegrees * k, 0f, CollapseRollDegrees * k);
            modelRoot.localScale = bindLocalScale;
        }

        void RestoreCollapsePose()
        {
            if (modelRoot == null || !hasBindPose) return;
            modelRoot.localPosition = bindLocalPos;
            modelRoot.localRotation = bindLocalRot;
            modelRoot.localScale = bindLocalScale;
        }

        void HideWingNode(Transform node, ref bool wasActive, ref bool hidden)
        {
            if (node == null || hidden) return;
            wasActive = node.gameObject.activeSelf;
            node.gameObject.SetActive(false);
            hidden = true;
            dirty = true;
        }

        void RestoreWingNodes()
        {
            if (frontWingHidden && frontWingNode != null)
                frontWingNode.gameObject.SetActive(frontWingWasActive);
            if (rearWingHidden && rearWingNode != null)
                rearWingNode.gameObject.SetActive(rearWingWasActive);
            frontWingHidden = false;
            rearWingHidden = false;
        }

        // =====================================================================================
        // Debris
        // =====================================================================================

        /// <summary>Both CarDamageVisual components fire on the same contact frame. Gate the
        /// shard burst on the frame so the event totals 22 shards, not 44; each car still runs
        /// its own wing/scrape/smoke branch. A scrubbed/rewound replay lands on a later frame
        /// and bursts again; ResetDamage intentionally leaves the gate alone.</summary>
        void SpawnShardsOnce(Vector3 origin, Vector3 dir)
        {
            if (sLastShardBurstFrame == Time.frameCount) return;
            sLastShardBurstFrame = Time.frameCount;
            SpawnShards(origin, dir);
        }

        void SpawnShards(Vector3 origin, Vector3 dir)
        {
            var rng = new Lcg(isHakkinen ? SeedHakkinen : SeedSchumacher);

            for (int i = 0; i < ShardCount; i++)
            {
                GameObject go = shardPool != null && i < shardPool.Length ? shardPool[i] : null;
                if (go == null) continue;

                Vector3 p0 = origin + rng.InsideUnitSphere() * 0.28f;
                Vector3 v = dir * rng.Range(1.2f, 3.4f)
                          + Vector3.up * rng.Range(1.8f, 5.2f)
                          + rng.InsideUnitSphere() * rng.Range(1.5f, 4.5f);
                if (v.y < 0.6f) v.y = 0.6f;

                float size = rng.Range(0.07f, 0.17f);
                Vector3 scale = new Vector3(
                    size * rng.Range(0.6f, 1.4f),
                    size * rng.Range(0.5f, 1.1f),
                    size * rng.Range(0.7f, 1.6f));

                int matIndex = ShardMaterialFor(i);
                MeshRenderer mr = go.GetComponent<MeshRenderer>();
                if (mr != null) mr.sharedMaterial = shardMats[matIndex];

                go.transform.localScale = scale;
                go.SetActive(true);
                AddDebris(ref rng, go.transform, p0, v, cachedGroundY, scale.y * 0.5f);
            }
        }

        /// <summary>Guarantee every body colour appears in the burst: 13 carbon, 3 white,
        /// 3 green, 3 red over the 22 shards.</summary>
        static int ShardMaterialFor(int index)
        {
            switch (index % 7)
            {
                case 2: return 1;   // white
                case 4: return 2;   // green
                case 6: return 3;   // red
                default: return 0;  // carbon black
            }
        }

        void SpawnWingFragment()
        {
            // Fallback for the single-mesh car: always a standalone flying wing.
            // CarB additionally suppresses the duplicate when a real front-wing node exists.
            if (isHakkinen && frontWingNode != null) return;

            bool rear = !isHakkinen;
            Vector3 at = rear ? cachedRear : cachedFront;
            if (!IsFinite(at)) at = EstimatedImpactPoint();

            Renderer[] rends = modelRoot != null
                ? modelRoot.GetComponentsInChildren<Renderer>(true)
                : null;
            float ground = cachedGroundY;
            if (rends != null)
            {
                bool any = false;
                for (int i = 0; i < rends.Length; i++)
                {
                    Renderer r = rends[i];
                    if (r == null || r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                    if (r.bounds.size.sqrMagnitude < 1e-8f) continue;
                    ground = any ? Mathf.Min(ground, r.bounds.min.y) : r.bounds.min.y;
                    any = true;
                }
            }

            var rng = new Lcg(isHakkinen ? SeedHakkinen ^ 0x9E3779B9u : SeedSchumacher ^ 0x9E3779B9u);
            Vector3 v = (rear ? -FlatForward() : FlatForward()) * rng.Range(1.6f, 3.0f)
                      + Vector3.up * rng.Range(2.8f, 4.2f)
                      + rng.InsideUnitSphere() * 1.4f;
            v.y = Mathf.Max(v.y, 1.2f);

            float s = rear ? 0.72f : 1f;
            Vector3 scale = new Vector3(s, s, s);
            Vector3 p0 = at + rng.InsideUnitSphere() * 0.12f;
            EnsureWingMaterial();

            GameObject go = wingPool;
            if (go == null) return;
            MeshRenderer mr = go.GetComponent<MeshRenderer>();
            if (mr != null) mr.sharedMaterial = wingMat;
            go.transform.localScale = scale;
            go.SetActive(true);
            AddDebris(ref rng, go.transform, p0, v, ground, 0.06f * s);
        }

        void BuildDebrisPool()
        {
            // Scene-root pool, unparented: the scatter stays where the crash happened even while
            // the car spins away, and does not inherit the diorama's tabletop/real-scale morph.
            poolRoot = new GameObject("CarDamageDebris_" + (isHakkinen ? "B" : "A"));
            shardPool = new GameObject[ShardCount];
            for (int i = 0; i < ShardCount; i++)
                shardPool[i] = CreatePooledDebris("Shard" + (i + 1), shardMesh, shardMats[0]);
            wingPool = CreatePooledDebris("Wing", wingMesh, null);
        }

        GameObject CreatePooledDebris(string name, Mesh mesh, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(poolRoot.transform, false);
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            go.SetActive(false);
            return go;
        }

        void AddDebris(ref Lcg rng, Transform tr, Vector3 p0, Vector3 v0, float groundY, float restY)
        {
            if (tr == null) return;

            Vector3 spinAxis = rng.InsideUnitSphere();
            if (spinAxis.sqrMagnitude < 1e-6f) spinAxis = Vector3.up;
            spinAxis.Normalize();

            var d = new Debris
            {
                t = tr,
                p0 = p0,
                v0 = v0,
                groundY = groundY,
                restY = restY,
                spinAxis = spinAxis,
                spin0 = rng.Range(0f, 360f),
                spinSpeed = rng.Range(160f, 540f),
                baseRot = Quaternion.Euler(rng.Range(0f, 360f), rng.Range(0f, 360f), rng.Range(0f, 360f))
            };

            float y0 = p0.y;
            float vy = v0.y;
            float floor = d.groundY + d.restY;
            float disc = vy * vy + 2f * DebrisGravity * (y0 - floor);
            float tb = disc <= 0f ? 0f : (vy + Mathf.Sqrt(disc)) / DebrisGravity;
            if (!IsFinite(tb) || tb < 0f) tb = 0f;
            d.tBounce = tb;
            d.pBounce = p0 + v0 * tb + new Vector3(0f, -0.5f * DebrisGravity * tb * tb, 0f);
            d.vSlide = new Vector3(v0.x * 0.55f, 0f, v0.z * 0.55f);
            float vyImpact = vy - DebrisGravity * tb;
            d.bounceVy = Mathf.Max(0f, -vyImpact * BounceRestitution);

            debris.Add(d);
            UpdateOneDebris(d, 0f);
        }

        /// <summary>Analytic ballistic flight + one damped road bounce. Evaluates the whole
        /// scatter as a pure function of elapsed time, so a scrub can jump anywhere.</summary>
        void UpdateDebris(float elapsed)
        {
            float t = Mathf.Max(0f, elapsed);
            for (int i = 0; i < debris.Count; i++)
                UpdateOneDebris(debris[i], t);
        }

        void UpdateOneDebris(Debris d, float t)
        {
            if (d.t == null) return;

            Vector3 p;
            float angle;
            if (t <= d.tBounce)
            {
                p = d.p0 + d.v0 * t + new Vector3(0f, -0.5f * DebrisGravity * t * t, 0f);
                angle = d.spin0 + d.spinSpeed * t;
            }
            else
            {
                float tau = t - d.tBounce;
                float floor = d.groundY + d.restY;
                float y = floor + d.bounceVy * tau - 0.5f * DebrisGravity * tau * tau;
                if (y < floor) y = floor;

                float slide = (1f - Mathf.Exp(-SlideFriction * tau)) / SlideFriction;
                p = d.pBounce + d.vSlide * slide;
                p.y = y;
                angle = d.spin0 + d.spinSpeed * Mathf.Min(t, d.tBounce + 0.4f);
            }

            d.t.SetPositionAndRotation(p, Quaternion.AngleAxis(angle, d.spinAxis) * d.baseRot);
        }

        void ClearDebris()
        {
            if (shardPool != null)
            {
                for (int i = 0; i < shardPool.Length; i++)
                    if (shardPool[i] != null) shardPool[i].SetActive(false);
            }
            if (wingPool != null) wingPool.SetActive(false);
            debris.Clear();
        }

        // =====================================================================================
        // Particle systems
        // =====================================================================================

        void EnsureBuilt()
        {
            if (built) return;
            built = true;

            shardMesh = BuildShardMesh();
            wingMesh = BuildWingMesh();
            puffMesh = BuildPuffMesh();

            shardMats = new Material[4];
            shardMats[0] = MakeMaterial("GhostLap/Hologram", ShardCarbon, 0.9f, false);
            shardMats[1] = MakeMaterial("GhostLap/Hologram", ShardWhite, 1.5f, false);
            shardMats[2] = MakeMaterial("GhostLap/Hologram", ShardGreen, 1.7f, false);
            shardMats[3] = MakeMaterial("GhostLap/Hologram", ShardRed, 1.8f, false);
            smokeMat = MakeMaterial("GhostLap/Hologram", SmokeTint, 0.55f, false);
            steamMat = MakeMaterial("GhostLap/Hologram", SteamTint, 0.75f, false);
            sparkMat = MakeMaterial("GhostLap/NeonRibbon", SparkTint, 3.0f, true);

            effectsRoot = new GameObject("CarDamageFX");
            effectsRoot.transform.SetParent(transform, false);

            smoke = BuildSmoke(smokeMat);
            steam = BuildSteam(steamMat);
            noseSparks = BuildNoseSparks(sparkMat);
            scrapeSparks = BuildScrapeSparks(sparkMat);

            BuildDebrisPool();
        }

        void EnsureWingMaterial()
        {
            Color c = isHakkinen ? new Color(0.82f, 0.10f, 0.12f) : new Color(0.12f, 0.55f, 0.30f);
            if (wingMat == null)
                wingMat = MakeMaterial("GhostLap/Hologram", c, 2.2f, false);
            else
                wingMat.SetColor("_Color", c);
        }

        ParticleSystem CreateSystem(string name, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(effectsRoot != null ? effectsRoot.transform : transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Local;
            main.maxParticles = 64;

            var r = ps.GetComponent<ParticleSystemRenderer>();
            if (mat != null) r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.sortingFudge = 2f;
            return ps;
        }

        ParticleSystem BuildSmoke(Material mat)
        {
            var ps = CreateSystem("DamageSmoke", mat);
            var main = ps.main;
            main.duration = 20f;
            main.loop = false;
            main.startLifetime = new ParticleSystem.MinMaxCurve(2.8f, 4.8f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.25f, 0.9f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.55f, 1.4f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, 6.283f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.24f, 0.25f, 0.27f), new Color(0.07f, 0.07f, 0.08f));
            main.gravityModifier = -0.04f;   // slow rise
            main.maxParticles = 96;

            var em = ps.emission;
            em.enabled = true;
            em.rateOverTime = 9f;

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.20f;

            var sol = ps.sizeOverLifetime;
            sol.enabled = true;
            sol.size = new ParticleSystem.MinMaxCurve(1f, GrowShrinkCurve(0.22f, 1.18f));

            var rot = ps.rotationOverLifetime;
            rot.enabled = true;
            rot.z = new ParticleSystem.MinMaxCurve(-0.35f, 0.35f);

            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Mesh;
            r.mesh = puffMesh;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        ParticleSystem BuildSteam(Material mat)
        {
            var ps = CreateSystem("DamageSteam", mat);
            var main = ps.main;
            main.duration = 10f;
            main.loop = false;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.1f, 2.3f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.9f, 2.0f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.22f, 0.62f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, 6.283f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.92f, 0.96f, 1f), new Color(0.72f, 0.80f, 0.88f));
            main.gravityModifier = -0.06f;
            main.maxParticles = 72;

            var em = ps.emission;
            em.enabled = true;
            em.rateOverTime = 13f;

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.14f;

            var sol = ps.sizeOverLifetime;
            sol.enabled = true;
            sol.size = new ParticleSystem.MinMaxCurve(1f, GrowShrinkCurve(0.28f, 1.35f));

            var rot = ps.rotationOverLifetime;
            rot.enabled = true;
            rot.z = new ParticleSystem.MinMaxCurve(-0.6f, 0.6f);

            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Mesh;
            r.mesh = puffMesh;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        ParticleSystem BuildNoseSparks(Material mat)
        {
            var ps = CreateSystem("DamageShortSparks", mat);
            var main = ps.main;
            main.duration = 4f;
            main.loop = true;                 // intermittent crackle, not a firework
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.18f, 0.5f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(1.5f, 4.5f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.025f, 0.07f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1f, 0.95f, 0.7f), new Color(1f, 0.42f, 0.10f));
            main.gravityModifier = 1.4f;
            main.maxParticles = 100;

            var em = ps.emission;
            em.enabled = true;
            em.rateOverTime = 0f;
            em.SetBursts(new[]
            {
                new ParticleSystem.Burst(0.15f, (short)5),
                new ParticleSystem.Burst(1.55f, (short)3),
                new ParticleSystem.Burst(3.00f, (short)6)
            });

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.07f;

            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch;
            r.velocityScale = 0.05f;
            r.lengthScale = 1.6f;

            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        ParticleSystem BuildScrapeSparks(Material mat)
        {
            var ps = CreateSystem("DamageRearScrape", mat);
            var main = ps.main;
            main.duration = 0.5f;
            main.loop = false;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.2f, 0.7f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(2.5f, 8.5f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.03f, 0.09f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1f, 0.9f, 0.6f), new Color(1f, 0.38f, 0.08f));
            main.gravityModifier = 1.1f;
            main.maxParticles = 140;

            var em = ps.emission;
            em.enabled = true;
            em.rateOverTime = 0f;
            em.SetBursts(new[]
            {
                new ParticleSystem.Burst(0f, (short)40),
                new ParticleSystem.Burst(0.08f, (short)20)
            });

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 55f;
            shape.radius = 0.12f;

            // Cone emits along local +Z: aim it backwards and slightly down from the tail.
            ps.transform.localRotation = Quaternion.Euler(20f, 180f, 0f);

            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch;
            r.velocityScale = 0.06f;
            r.lengthScale = 2f;

            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        static AnimationCurve GrowShrinkCurve(float start, float peak)
        {
            return new AnimationCurve(
                new Keyframe(0f, start),
                new Keyframe(0.18f, peak * 0.85f),
                new Keyframe(0.55f, peak),
                new Keyframe(1f, 0.12f));
        }

        static Material MakeMaterial(string shaderName, Color color, float intensity, bool neon)
        {
            Shader shader = Shader.Find(shaderName);
            if (shader == null)
            {
                Debug.LogWarning("[CarDamageVisual] Project shader " + shaderName +
                                 " missing — damage material falls back to the renderer default.");
                return null;
            }

            var mat = new Material(shader);
            mat.SetColor("_Color", color);
            mat.SetFloat("_Intensity", intensity);
            if (neon)
            {
                mat.SetFloat("_FlowSpeed", 2.6f);
                mat.SetFloat("_Softness", 0.6f);
                mat.SetFloat("_Fade", 1f);
            }
            else
            {
                mat.SetFloat("_ScanSpeed", 11f);
                mat.SetFloat("_ScanDensity", 150f);
                mat.SetFloat("_Flicker", 0.05f);
            }
            return mat;
        }

        static void EnsurePlaying(ParticleSystem ps)
        {
            if (ps == null || ps.isPlaying) return;
            ps.Clear(true);
            ps.Play(true);
        }

        static void PlayOneShot(ParticleSystem ps)
        {
            if (ps == null) return;
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ps.Play(true);
        }

        static void StopAndClear(ParticleSystem ps)
        {
            if (ps == null) return;
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ps.Clear(true);
        }

        // =====================================================================================
        // Procedural meshes (Shard = faceted chunk, Wing = plate + endplates, Puff = low-poly ball)
        // =====================================================================================

        static Mesh BuildShardMesh()
        {
            // An irregular box, flat-shaded: the non-uniform instance scale + tumble sells the
            // carbon-fibre shard read without any texture.
            Vector3[] c =
            {
                new Vector3(-0.50f, -0.42f, -0.46f),
                new Vector3( 0.48f, -0.50f, -0.38f),
                new Vector3( 0.52f, -0.45f,  0.50f),
                new Vector3(-0.46f, -0.48f,  0.44f),
                new Vector3(-0.40f,  0.50f, -0.42f),
                new Vector3( 0.44f,  0.44f, -0.50f),
                new Vector3( 0.50f,  0.50f,  0.42f),
                new Vector3(-0.52f,  0.46f,  0.50f)
            };
            int[] q =
            {
                0, 1, 5, 4,   // -Z
                2, 3, 7, 6,   // +Z
                0, 4, 7, 3,   // -X
                1, 2, 6, 5,   // +X
                4, 5, 6, 7,   // +Y
                0, 3, 2, 1    // -Y
            };

            var verts = new List<Vector3>(36);
            var tris = new List<int>(36);
            for (int f = 0; f < 6; f++)
            {
                int a = q[f * 4], b = q[f * 4 + 1], d = q[f * 4 + 2], e = q[f * 4 + 3];
                AddTri(verts, tris, c[a], c[b], c[d]);
                AddTri(verts, tris, c[a], c[d], c[e]);
            }
            return FinishMesh("CarDamageShard", verts, tris);
        }

        static Mesh BuildWingMesh()
        {
            var verts = new List<Vector3>(256);
            var tris = new List<int>(256);
            // Main plane, tapered and slightly swept.
            AddWingQuad(verts, tris,
                new Vector3(-0.85f, -0.03f, -0.13f), new Vector3(0.85f, -0.03f, -0.17f),
                new Vector3(0.85f, 0.03f, 0.17f), new Vector3(-0.85f, 0.03f, 0.13f), 0.03f);
            // Endplates.
            AddBox(verts, tris, new Vector3(-0.88f, -0.13f, -0.20f), new Vector3(-0.80f, 0.11f, 0.20f));
            AddBox(verts, tris, new Vector3(0.80f, -0.13f, -0.20f), new Vector3(0.88f, 0.11f, 0.20f));
            return FinishMesh("CarDamageWing", verts, tris);
        }

        static void AddWingQuad(List<Vector3> v, List<int> t,
                                Vector3 a, Vector3 b, Vector3 c, Vector3 d, float thick)
        {
            Vector3 down = Vector3.down * (thick * 2f);
            Vector3 ad = a + down, bd = b + down, cd = c + down, dd = d + down;

            AddTri(v, t, a, b, c);            // top
            AddTri(v, t, a, c, d);
            AddTri(v, t, ad, cd, bd);         // bottom
            AddTri(v, t, ad, dd, cd);
            AddQuad(v, t, b, a, ad, bd);      // sides
            AddQuad(v, t, c, b, bd, cd);
            AddQuad(v, t, d, c, cd, dd);
            AddQuad(v, t, a, d, dd, ad);
        }

        static void AddBox(List<Vector3> v, List<int> t, Vector3 min, Vector3 max)
        {
            // Six independent quads → flat normals.
            Vector3 p000 = new Vector3(min.x, min.y, min.z);
            Vector3 p100 = new Vector3(max.x, min.y, min.z);
            Vector3 p110 = new Vector3(max.x, max.y, min.z);
            Vector3 p010 = new Vector3(min.x, max.y, min.z);
            Vector3 p001 = new Vector3(min.x, min.y, max.z);
            Vector3 p101 = new Vector3(max.x, min.y, max.z);
            Vector3 p111 = new Vector3(max.x, max.y, max.z);
            Vector3 p011 = new Vector3(min.x, max.y, max.z);

            AddQuad(v, t, p000, p100, p101, p001); // -Y
            AddQuad(v, t, p010, p011, p111, p110); // +Y
            AddQuad(v, t, p000, p001, p011, p010); // -X
            AddQuad(v, t, p100, p110, p111, p101); // +X
            AddQuad(v, t, p000, p010, p110, p100); // -Z
            AddQuad(v, t, p001, p101, p111, p011); // +Z
        }

        static void AddQuad(List<Vector3> v, List<int> t, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            int i = v.Count;
            v.Add(a); v.Add(b); v.Add(c); v.Add(d);
            t.Add(i); t.Add(i + 1); t.Add(i + 2);
            t.Add(i); t.Add(i + 2); t.Add(i + 3);
        }

        static void AddTri(List<Vector3> v, List<int> t, Vector3 a, Vector3 b, Vector3 c)
        {
            int i = v.Count;
            v.Add(a); v.Add(b); v.Add(c);
            t.Add(i); t.Add(i + 1); t.Add(i + 2);
        }

        static Mesh BuildPuffMesh()
        {
            const int segments = 8;
            const int rings = 5;
            var verts = new List<Vector3>(2 + (rings - 1) * segments);
            var tris = new List<int>(segments * rings * 6);

            Vector3 top = new Vector3(0f, 0.5f, 0f);
            Vector3 bottom = new Vector3(0f, -0.5f, 0f);
            int topI = 0, bottomI = 1;
            verts.Add(top);
            verts.Add(bottom);

            int ringStart = verts.Count;
            for (int r = 1; r < rings; r++)
            {
                float phi = Mathf.PI * r / rings;
                float y = Mathf.Cos(phi) * 0.5f;
                float rad = Mathf.Sin(phi) * 0.5f;
                for (int s = 0; s < segments; s++)
                {
                    float theta = 2f * Mathf.PI * s / segments;
                    verts.Add(new Vector3(Mathf.Cos(theta) * rad, y, Mathf.Sin(theta) * rad));
                }
            }

            for (int s = 0; s < segments; s++)
            {
                int a = ringStart + s;
                int b = ringStart + (s + 1) % segments;
                tris.Add(topI); tris.Add(a); tris.Add(b);
            }

            for (int r = 0; r < rings - 2; r++)
            {
                int row0 = ringStart + r * segments;
                int row1 = row0 + segments;
                for (int s = 0; s < segments; s++)
                {
                    int a = row0 + s;
                    int b = row0 + (s + 1) % segments;
                    int c = row1 + (s + 1) % segments;
                    int d = row1 + s;
                    tris.Add(a); tris.Add(c); tris.Add(b);
                    tris.Add(a); tris.Add(d); tris.Add(c);
                }
            }

            int lastRow = ringStart + (rings - 2) * segments;
            for (int s = 0; s < segments; s++)
            {
                int a = lastRow + s;
                int b = lastRow + (s + 1) % segments;
                tris.Add(bottomI); tris.Add(b); tris.Add(a);
            }

            return FinishMesh("CarDamagePuff", verts, tris);
        }

        static Mesh FinishMesh(string name, List<Vector3> verts, List<int> tris)
        {
            var m = new Mesh { name = name };
            m.SetVertices(verts);
            m.SetTriangles(tris, 0);
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        // =====================================================================================
        // Small helpers
        // =====================================================================================

        static bool IsFinite(float f)
        {
            return !float.IsNaN(f) && !float.IsInfinity(f);
        }

        static bool IsFinite(Vector3 v)
        {
            return IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);
        }
    }
}
