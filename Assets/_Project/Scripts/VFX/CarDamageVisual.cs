using System.Collections.Generic;
using UnityEngine;

namespace GhostLap
{
    /// <summary>
    /// 1990 Macau Lisboa crash damage for one car.
    ///
    /// CarA (Schumacher): the rear wing is torn off at contact. Because the source car is ONE
    /// mesh, a dark blue/black "torn wing" substitute is placed over the tail so the car reads
    /// as damaged/wingless, and a separate wing-shaped fragment is launched analytically
    /// (8.5 m/s up, slight backward tumble) to a 3.5-4.5 m apex before it lands and slides.
    ///
    /// CarB (Häkkinen): four world-space locked-tire smoke emitters at the wheel positions build
    /// a continuous white band while the car slides to the right barrier (0..2.6 s). At the
    /// barrier (dt >= 1.7 s) the nose is crushed (0.08 m drop, 3.5 deg pitch, 4 deg roll), a
    /// red/white front-wing substitute is pressed to the road, 15 front-wing debris pieces are
    /// scattered along the inside face of the right wall, a large low-saturation wall dust
    /// burst dominates, and a short restrained metal-spark burst (0.45 s) is emitted.
    ///
    /// Timeline determinism: every damage transform is a pure function of elapsed time after
    /// contact. The wing fragment and wall debris use analytic ballistic + one-bounce motion;
    /// the crush pose is recomputed from the cached bind pose; nothing is accumulated in
    /// Update(). ApplyDeterministicState can therefore be called every sampled frame, scrubbed
    /// anywhere, and rewound below contact (which fully resets and re-arms the event).
    ///
    /// Rendering: only project shaders (GhostLap/Hologram for puffs/dust/steam and shards,
    /// GhostLap/NeonRibbon for the short metal sparks). Both are referenced by scene materials,
    /// carry the SPI stereo macros and survive player-build shader stripping. The Hologram
    /// shader has a fixed 0.75..1 alpha (it ignores per-particle colour), so the thick white
    /// smoke is built from many large, light-gray, low-intensity overlapping puffs instead of
    /// per-particle transparency.
    /// </summary>
    public class CarDamageVisual : MonoBehaviour
    {
        // ---- Timeline / pose tuning ---------------------------------------------------------
        const float WallHitDelayDefault = 1.7f;   // contact -> right-wall slam (s)
        const float SkidSmokeSeconds = 2.6f;      // locked-tire smoke emission window (s)
        const float SkidSmokeClearSeconds = 4.6f; // fully clear faded smoke at/after this (s)
        const float WallDustClearSeconds = 3.2f;  // wall dust is gone by then (s after slam)
        const float WallSparkSeconds = 0.45f;     // restrained scrape burst (s)
        const float CrushDropMeters = 0.08f;      // CarB body drop at the wall
        const float CrushPitchDegrees = 3.5f;     // nose-down
        const float CrushRollDegrees = 4f;        // right-side-down
        const float MaxTimelineElapsed = 600f;

        // ---- Wing toss tuning ---------------------------------------------------------------
        const float WingLocalY = 0.93f;
        const float WingLocalZ = -1.9f;
        const float WingUpSpeed = 8.5f;           // mandated initial upward velocity
        const float WingBackSpeed = 1.1f;
        const float WingSideSpeed = 0.35f;
        const float WingSpinSpeed = 420f;         // deg/s, end-over-end yaw tumble
        const float WingRestY = 0.06f;

        // ---- Debris tuning ------------------------------------------------------------------
        const int ShardCount = 22;                // small secondary carbon burst (old event)
        const int WallDebrisCount = 15;           // 12-18 white/red front-wing pieces
        const float DebrisGravity = 9.81f * 1.15f;
        const float BounceRestitution = 0.32f;
        const float SlideFriction = 2.2f;
        const uint SeedSchumacher = 0x53434833u; // "SCH3"
        const uint SeedHakkinen = 0x48414B32u;   // "HAK2"
        const uint SeedWallDebris = 0x57414C4Cu; // "WALL"

        // Both cars' components are driven on the same contact frame; only one 22-shard burst
        // may be emitted for the event. ResetDamage deliberately does not touch this, so a
        // later replay re-crosses the contact on a new frame and bursts again.
        static int sLastShardBurstFrame = -1;

        static readonly Color ShardCarbon = new Color(0.055f, 0.06f, 0.065f);
        static readonly Color ShardWhite = new Color(0.90f, 0.90f, 0.86f);
        static readonly Color ShardGreen = new Color(0.10f, 0.62f, 0.28f);
        static readonly Color ShardRed = new Color(0.82f, 0.10f, 0.10f);
        static readonly Color WingDark = new Color(0.035f, 0.060f, 0.140f); // dark blue/black
        static readonly Color NoseRed = new Color(0.55f, 0.035f, 0.045f);
        static readonly Color NoseWhite = new Color(0.88f, 0.88f, 0.84f);
        static readonly Color SkidWhite = new Color(0.86f, 0.87f, 0.86f);
        static readonly Color WallDustGrey = new Color(0.76f, 0.77f, 0.76f);
        static readonly Color SteamTint = new Color(0.86f, 0.92f, 0.98f);
        static readonly Color EngineTint = new Color(0.70f, 0.74f, 0.78f);
        static readonly Color SparkTint = new Color(1f, 0.86f, 0.68f);
        static readonly Color ScrapeTint = new Color(1f, 0.80f, 0.58f);

        // Local wheel-area emitter offsets (single mesh: the 47-material Model child has no
        // independent wheel nodes). Car local +Z is the nose, y=0 is the wheel bottom.
        static readonly Vector3[] SkidWheelOffsets =
        {
            new Vector3(-0.80f, 0.20f,  1.40f),
            new Vector3( 0.80f, 0.20f,  1.40f),
            new Vector3(-0.80f, 0.20f, -1.40f),
            new Vector3( 0.80f, 0.20f, -1.40f)
        };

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
        Material wingSubMat, wingFragMat;
        Material noseRedMat, noseWhiteMat;
        Material wallDebrisWhiteMat, wallDebrisRedMat;
        Material skidSmokeMat, wallDustMat, steamMat, engineSmokeMat, sparkMat, scrapeMat;
        GameObject effectsRoot;
        ParticleSystem[] skidSmoke;
        ParticleSystem engineSmoke, steam, scrapeSparks, wallDust, wallSparks;

        GameObject poolRoot;
        GameObject[] shardPool;
        GameObject wingPool;
        GameObject[] wallDebrisPool;

        GameObject wingSubstitute, noseCrushRoot;
        bool wingSubstituteVisible, noseCrushVisible;

        // ---- Crash state --------------------------------------------------------------------
        bool impactTriggered;
        bool wallImpactTriggered;
        bool crashedState;
        bool dirty;
        bool skidActive, skidEmitting;
        bool wingLaunched;

        Vector3 impactPos, impactDir;
        Vector3 wallPos, wallNormal;
        bool hasWallData;

        Vector3 cachedFront, cachedRear;
        float cachedGroundY;

        readonly List<Debris> debris = new List<Debris>(ShardCount + 1);
        readonly List<Debris> wallDebris = new List<Debris>(WallDebrisCount);
        Debris wingDebris;

        /// <summary>One scattered piece. All motion is analytic so timeline scrubs are exact.</summary>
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

        /// <summary>Bind the car once. <paramref name="modelRoot"/> is the textured prefab root
        /// (its "Model" child holds the 47-material mesh); pass null to auto-find the first mesh
        /// child. Safe to call again with the same arguments (no-op) and resets cleanly when the
        /// model changes.</summary>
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
                EnsureSubstituteObjects();
                CacheAnchors();
            }
            bound = true;
            EnsureBuilt();
        }

        /// <summary>Contact instant (dt = 0). Spawns the small secondary shard burst, the
        /// CarA wing substitute + flying wing fragment, or starts the CarB locked-tire smoke.
        /// Repeated calls without a reset are ignored.</summary>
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

            if (isHakkinen)
            {
                // Locked front tires: the white smoke is the dominant contact visual for CarB.
                SetSkidSmokeActive(true, 1f);
                EnsurePlaying(engineSmoke);      // minimal cool-white engine haze
            }
            else
            {
                // Schumacher: the rear wing (baked into the single mesh) is replaced by a torn
                // dark substitute over the tail and a separate wing fragment is tossed up.
                HideWingNode(rearWingNode, ref rearWingWasActive, ref rearWingHidden);
                ShowWingSubstitute();
                LaunchWingFragment();
                PlayOneShot(scrapeSparks);       // one short, pale rear scrape
            }
        }

        /// <summary>Primary timeline hook (TheaterMode A): a pure function of elapsed time after
        /// contact. Safe to call every sampled frame, in any order, including direct scrubs.
        /// elapsed &lt; 0 fully resets; 0..wallHitDelay is the wing-pop/smoke phase; at/after
        /// wallHitDelay the CarB nose is crushed and the wall dust/debris/sparks state is applied.
        /// The wall slam is triggered exactly once per event (not per frame).</summary>
        public void ApplyDeterministicState(float elapsedAfterContact, float wallHitDelay)
        {
            AutoBindIfNeeded();
            EnsureBuilt();

            if (!IsFinite(elapsedAfterContact)) elapsedAfterContact = 0f;
            if (elapsedAfterContact < 0f)
            {
                ResetDamage();
                return;
            }

            if (!IsFinite(wallHitDelay) || wallHitDelay < 0.01f)
                wallHitDelay = WallHitDelayDefault;

            float elapsed = Mathf.Clamp(elapsedAfterContact, 0f, MaxTimelineElapsed);

            if (!impactTriggered)
            {
                // A scrub landed straight into the aftermath: synthesize the contact from the
                // car's current pose so the wing/debris/smoke state is still complete.
                CacheAnchors();
                TriggerImpact(EstimatedImpactPoint(), FlatForward());
            }

            crashedState = true;
            dirty = true;

            bool afterWall = elapsed >= wallHitDelay;
            float wallElapsed = Mathf.Max(0f, elapsed - wallHitDelay);

            // Schumacher never settles into the wreck pose: keep his root exactly on the bind
            // transform through every scrubbed value (the flying wing is his only damage).
            if (!isHakkinen) RestoreCollapsePose();

            // Secondary carbon shards + the flying wing share this analytic update, so a scrub
            // to any instant shows the same scatter as live playback.
            UpdateDebris(elapsed);

            if (!afterWall)
            {
                // Rewinding from the wall phase restores the pre-slam pose and clears the wall.
                if (wallImpactTriggered) ClearWallImpactState();
                RestoreCollapsePose();
                HideNoseCrushSubstitute();
                RestoreWingNodesIfNeeded();
                if (isHakkinen) UpdateSkidSmokeForElapsed(elapsed);
            }
            else if (isHakkinen)
            {
                // Only the Häkkinen car hits the barrier; Schumacher stays flat and wingless.
                if (!wallImpactTriggered)
                {
                    // Wall dust/sparks are transient: only replay them when the scrub lands
                    // inside their live window. Debris + crush pose are always restored.
                    bool transient = wallElapsed <= WallDustClearSeconds;
                    if (!hasWallData)
                    {
                        wallPos = SynthesizedWallPoint();
                        wallNormal = SynthesizedWallNormal();
                        hasWallData = true;
                    }
                    SpawnWallImpact(wallPos, wallNormal, wallElapsed, transient);
                }
                else
                {
                    UpdateWallDebris(wallElapsed);
                    if (wallElapsed > WallDustClearSeconds && wallDust != null && wallDust.isPlaying)
                        StopAndClear(wallDust);
                }

                ApplyCrushPose();
                ShowNoseCrushSubstitute();
                EnsurePlaying(steam);            // faint white radiator wisp at the nose
                UpdateSkidSmokeForElapsed(elapsed);
            }

            UpdateWingForElapsed(elapsed);
        }

        /// <summary>Locked-tire smoke switch. true starts/continues the four wheel emitters at
        /// the requested intensity (1 = nominal); false stops emission AND clears the trail.
        /// Idempotent: calling true repeatedly only updates the emission multiplier.</summary>
        public void SetSkidSmokeActive(bool active, float intensity)
        {
            AutoBindIfNeeded();
            EnsureBuilt();

            if (!isHakkinen)
            {
                // Schumacher stays flat and keeps driving; only clear any stale CarB-style smoke.
                if (!active) StopSkidSmoke(true);
                return;
            }

            float i = IsFinite(intensity) ? Mathf.Clamp(intensity, 0f, 2f) : 0f;
            if (!active || i <= 0.001f)
            {
                StopSkidSmoke(true);
                return;
            }

            if (skidActive && skidEmitting)
            {
                ApplySkidIntensity(i);
                return;
            }

            for (int n = 0; n < skidSmoke.Length; n++)
            {
                ParticleSystem ps = skidSmoke[n];
                if (ps == null) continue;
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                ps.Play(true);
            }
            skidActive = true;
            skidEmitting = true;
            ApplySkidIntensity(i);
        }

        /// <summary>Right-wall slam (dt about 1.7 s). Spawns 15 white/red front-wing debris
        /// pieces pushed inward off the right barrier, the dominant gray-white wall dust burst,
        /// 40 short NeonRibbon sparks (0.45 s), and presses the crushed nose substitute down.
        /// Idempotent per event; ResetDamage re-arms it.</summary>
        public void TriggerWallImpact(Vector3 wallWorldPos, Vector3 wallNormalWorld)
        {
            AutoBindIfNeeded();
            EnsureBuilt();
            if (!isHakkinen) return;             // wall/front-wing damage is CarB's event
            if (wallImpactTriggered) return;

            if (!impactTriggered)
            {
                CacheAnchors();
                TriggerImpact(EstimatedImpactPoint(), FlatForward());
            }

            Vector3 n = SanitizeWallNormal(wallNormalWorld);
            Vector3 p = IsFinite(wallWorldPos) ? wallWorldPos : SynthesizedWallPoint();
            SpawnWallImpact(p, n, 0f, true);
        }

        /// <summary>Legacy theater hook. crashed=false is a full reset; crashed=true maps to the
        /// new deterministic state with the standard 1.7 s wall delay.</summary>
        public void ApplyCrashVisual(bool crashed, float elapsedAfterImpact)
        {
            if (!crashed)
            {
                ResetDamage();
                return;
            }
            ApplyDeterministicState(elapsedAfterImpact, WallHitDelayDefault);
        }

        /// <summary>Full rewind/reset: restore the bind pose and optional wing nodes, hide the
        /// wing/crush substitutes, clear every particle system, hide all debris, and re-arm the
        /// event. Leaves no residue; replaying TriggerImpact works again.</summary>
        public void ResetDamage()
        {
            if (!dirty && !impactTriggered && !wallImpactTriggered && !crashedState
                && debris.Count == 0 && wallDebris.Count == 0 && !wingLaunched
                && !skidActive && !wingSubstituteVisible && !noseCrushVisible
                && !frontWingHidden && !rearWingHidden)
                return;

            ClearWallImpactState();
            RestoreCollapsePose();
            RestoreWingNodes();
            HideWingSubstitute();
            HideNoseCrushSubstitute();

            if (skidSmoke != null)
                for (int i = 0; i < skidSmoke.Length; i++) StopAndClear(skidSmoke[i]);
            StopAndClear(engineSmoke);
            StopAndClear(steam);
            StopAndClear(scrapeSparks);
            StopAndClear(wallDust);
            StopAndClear(wallSparks);

            ClearDebris();
            wingLaunched = false;
            skidActive = false;
            skidEmitting = false;
            impactTriggered = false;
            wallImpactTriggered = false;
            crashedState = false;
            hasWallData = false;
            dirty = false;
        }

        void OnDestroy()
        {
            if (poolRoot != null) { DestroyRuntime(poolRoot); poolRoot = null; }
            if (effectsRoot != null) { DestroyRuntime(effectsRoot); effectsRoot = null; }
            if (wingSubstitute != null) { DestroyRuntime(wingSubstitute); wingSubstitute = null; }
            if (noseCrushRoot != null) { DestroyRuntime(noseCrushRoot); noseCrushRoot = null; }

            DestroyRuntime(shardMesh); shardMesh = null;
            DestroyRuntime(wingMesh); wingMesh = null;
            DestroyRuntime(puffMesh); puffMesh = null;

            if (shardMats != null)
                for (int i = 0; i < shardMats.Length; i++) DestroyRuntime(shardMats[i]);
            shardMats = null;

            DestroyRuntime(wingSubMat); wingSubMat = null;
            DestroyRuntime(wingFragMat); wingFragMat = null;
            DestroyRuntime(noseRedMat); noseRedMat = null;
            DestroyRuntime(noseWhiteMat); noseWhiteMat = null;
            DestroyRuntime(wallDebrisWhiteMat); wallDebrisWhiteMat = null;
            DestroyRuntime(wallDebrisRedMat); wallDebrisRedMat = null;
            DestroyRuntime(skidSmokeMat); skidSmokeMat = null;
            DestroyRuntime(wallDustMat); wallDustMat = null;
            DestroyRuntime(steamMat); steamMat = null;
            DestroyRuntime(engineSmokeMat); engineSmokeMat = null;
            DestroyRuntime(sparkMat); sparkMat = null;
            DestroyRuntime(scrapeMat); scrapeMat = null;

            debris.Clear();
            wallDebris.Clear();
            skidSmoke = null;
            shardPool = null;
            wallDebrisPool = null;
            wingPool = null;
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
            EnsureSubstituteObjects();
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
        /// supported state; the substitutes and flying fragment cover the visual loss.</summary>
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
                if (n.Length == 0 || n.StartsWith("cardamage", System.StringComparison.Ordinal)) continue;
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

        /// <summary>World-space front/rear/engine anchors from the current renderer bounds,
        /// stored as world positions and converted to local emitter positions so the emitters
        /// follow the car. Called at bind and impact only (never per frame).</summary>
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
            cachedGroundY = b.min.y;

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

        Vector3 RightOf(Vector3 forward)
        {
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            if (right.sqrMagnitude < 1e-6f || !IsFinite(right))
                right = (modelRoot != null ? modelRoot.right : transform.right);
            right.y = 0f;
            return right.sqrMagnitude > 1e-6f ? right.normalized : Vector3.right;
        }

        Vector3 SynthesizedWallPoint()
        {
            // The Häkkinen car ends against the RIGHT barrier. Without the track sample (a
            // direct scrub), use the contact tangent: right = Cross(up, tangent), and the
            // barrier face is about 1.3 m out from the car centre at the wall.
            Vector3 fwd = IsFinite(impactDir) && impactDir.sqrMagnitude > 1e-6f
                ? impactDir : FlatForward();
            Vector3 right = RightOf(fwd);
            Vector3 basePos = modelRoot != null ? modelRoot.position : transform.position;
            return basePos + right * 1.30f + Vector3.up * 0.45f;
        }

        Vector3 SynthesizedWallNormal()
        {
            Vector3 fwd = IsFinite(impactDir) && impactDir.sqrMagnitude > 1e-6f
                ? impactDir : FlatForward();
            return -RightOf(fwd);   // wall normal points from the wall INTO the track
        }

        Vector3 SanitizeWallNormal(Vector3 n)
        {
            n.y = 0f;
            if (n.sqrMagnitude < 1e-6f || !IsFinite(n)) return SynthesizedWallNormal();
            return n.normalized;
        }

        // =====================================================================================
        // Crash pose (recomputed from the bind pose, never accumulated)
        // =====================================================================================

        void ApplyCrushPose()
        {
            if (!isHakkinen) return;
            if (modelRoot == null || !hasBindPose) return;
            modelRoot.localPosition = bindLocalPos + Vector3.down * CrushDropMeters;
            modelRoot.localRotation = bindLocalRot * Quaternion.Euler(
                CrushPitchDegrees, 0f, CrushRollDegrees);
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

        void RestoreWingNodesIfNeeded()
        {
            if (frontWingHidden) RestoreWingNodes();
        }

        // =====================================================================================
        // Wing (substitute + analytic flying fragment)
        // =====================================================================================

        void ShowWingSubstitute()
        {
            if (wingSubstitute == null) return;
            wingSubstitute.SetActive(true);
            wingSubstituteVisible = true;
            dirty = true;
        }

        void HideWingSubstitute()
        {
            if (wingSubstitute != null) wingSubstitute.SetActive(false);
            wingSubstituteVisible = false;
        }

        void LaunchWingFragment()
        {
            if (wingLaunched || wingPool == null) return;

            Vector3 p0 = WingWorldPosition();
            float ground = IsFinite(cachedGroundY) ? cachedGroundY : p0.y - 2.5f;

            Vector3 fwd = FlatForward();
            Vector3 right = RightOf(fwd);
            Vector3 v0 = Vector3.up * WingUpSpeed
                       - fwd * WingBackSpeed
                       + right * WingSideSpeed;

            Vector3 spinAxis = (right + Vector3.up * 0.18f).normalized;
            Quaternion baseRot = modelRoot != null ? modelRoot.rotation : transform.rotation;

            wingPool.transform.localScale = Vector3.one;
            wingPool.SetActive(true);

            wingDebris = MakeDebris(wingPool.transform, p0, v0, ground, WingRestY,
                spinAxis, 0f, WingSpinSpeed, baseRot);
            debris.Add(wingDebris);
            UpdateOneDebris(wingDebris, 0f);
            wingLaunched = true;
            dirty = true;
        }

        void UpdateWingForElapsed(float elapsed)
        {
            if (wingLaunched) UpdateOneDebris(wingDebris, Mathf.Max(0f, elapsed));
            if (!isHakkinen)
            {
                // The tail keeps the torn-wing substitute through Beats C and D.
                ShowWingSubstitute();
            }
        }

        Vector3 WingWorldPosition()
        {
            Vector3 local = new Vector3(0f, WingLocalY, WingLocalZ);
            return modelRoot != null ? modelRoot.TransformPoint(local) : transform.TransformPoint(local);
        }

        // =====================================================================================
        // Debris (shards + wall pieces + flying wing)
        // =====================================================================================

        /// <summary>Both CarDamageVisual components fire on the same contact frame. Gate the
        /// shard burst on the frame so the secondary carbon event totals 22 shards, not 44; each
        /// car still runs its own wing/scrape/smoke branch. A scrubbed replay lands on a later
        /// frame and bursts again; ResetDamage intentionally leaves the gate alone.</summary>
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

                Vector3 p0 = origin + rng.InsideUnitSphere() * 0.26f;
                Vector3 v = dir * rng.Range(0.7f, 1.9f)
                          + Vector3.up * rng.Range(1.0f, 3.0f)
                          + rng.InsideUnitSphere() * rng.Range(0.8f, 2.4f);
                if (v.y < 0.5f) v.y = 0.5f;

                float size = rng.Range(0.05f, 0.12f);
                Vector3 scale = new Vector3(
                    size * rng.Range(0.6f, 1.4f),
                    size * rng.Range(0.5f, 1.1f),
                    size * rng.Range(0.7f, 1.6f));

                MeshRenderer mr = go.GetComponent<MeshRenderer>();
                if (mr != null) mr.sharedMaterial = shardMats[ShardMaterialFor(i)];

                go.transform.localScale = scale;
                go.SetActive(true);
                AddDebrisToList(debris, ref rng, go.transform, p0, v, cachedGroundY, scale.y * 0.5f);
            }
        }

        /// <summary>Guarantee every body colour appears in the small burst: 16 carbon, 2 white,
        /// 2 green, 2 red over the 22 shards.</summary>
        static int ShardMaterialFor(int index)
        {
            switch (index % 11)
            {
                case 3: return 1;   // white
                case 6: return 2;   // green
                case 9: return 3;   // red
                default: return 0;  // carbon black
            }
        }

        void BuildDebrisPool()
        {
            // Scene-root pool, unparented: the scatter stays where the crash happened even while
            // the car spins away, and does not inherit the diorama's tabletop/real-scale morph.
            poolRoot = new GameObject("CarDamageDebris_" + (isHakkinen ? "B" : "A"));
            shardPool = new GameObject[ShardCount];
            for (int i = 0; i < ShardCount; i++)
                shardPool[i] = CreatePooledDebris("Shard" + (i + 1), shardMesh, shardMats[0]);
            wingPool = CreatePooledDebris("Wing", wingMesh, wingFragMat);

            wallDebrisPool = new GameObject[WallDebrisCount];
            for (int i = 0; i < WallDebrisCount; i++)
                wallDebrisPool[i] = CreatePooledDebris(
                    "WallDebris" + (i + 1), shardMesh,
                    (i & 1) == 0 ? wallDebrisWhiteMat : wallDebrisRedMat);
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

        Debris MakeDebris(Transform tr, Vector3 p0, Vector3 v0, float groundY, float restY,
                          Vector3 spinAxis, float spin0, float spinSpeed, Quaternion baseRot)
        {
            var d = new Debris
            {
                t = tr,
                p0 = p0,
                v0 = v0,
                groundY = groundY,
                restY = restY,
                spinAxis = spinAxis,
                spin0 = spin0,
                spinSpeed = spinSpeed,
                baseRot = baseRot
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
            return d;
        }

        void AddDebrisToList(List<Debris> list, ref Lcg rng, Transform tr,
                             Vector3 p0, Vector3 v0, float groundY, float restY)
        {
            if (tr == null) return;

            Vector3 spinAxis = rng.InsideUnitSphere();
            if (spinAxis.sqrMagnitude < 1e-6f) spinAxis = Vector3.up;
            spinAxis.Normalize();

            Debris d = MakeDebris(tr, p0, v0, groundY, restY, spinAxis,
                rng.Range(0f, 360f), rng.Range(160f, 540f),
                Quaternion.Euler(rng.Range(0f, 360f), rng.Range(0f, 360f), rng.Range(0f, 360f)));
            list.Add(d);
            UpdateOneDebris(d, 0f);
        }

        /// <summary>Evaluates the secondary shard burst + flying wing as a pure function of
        /// elapsed time. Called from ApplyDeterministicState (never from Update).</summary>
        void UpdateDebris(float elapsed)
        {
            float t = Mathf.Max(0f, elapsed);
            for (int i = 0; i < debris.Count; i++)
                UpdateOneDebris(debris[i], t);
        }

        /// <summary>Analytic ballistic flight + one damped road bounce. Evaluates the whole
        /// scatter as a pure function of elapsed time, so a scrub can jump anywhere.</summary>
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
        // Wall impact (debris + dust + restrained sparks)
        // =====================================================================================

        /// <summary>Spawn/restart the wall event. wallElapsed is seconds since the slam; it only
        /// gates the transient dust/sparks during a direct scrub (debris and crush pose always
        /// restore). Public TriggerWallImpact calls this with wallElapsed 0.</summary>
        void SpawnWallImpact(Vector3 wp, Vector3 n, float wallElapsed, bool allowTransient)
        {
            wallPos = wp;
            wallNormal = n;
            hasWallData = true;
            wallImpactTriggered = true;
            dirty = true;

            SpawnWallDebris(wp, n);
            UpdateWallDebris(wallElapsed);

            if (allowTransient)
            {
                PlayWallDust(wp, n);
                if (wallElapsed <= WallSparkSeconds + 0.1f) PlayWallSparks(wp, n);
                else StopAndClear(wallSparks);
            }
            else
            {
                StopAndClear(wallDust);
                StopAndClear(wallSparks);
            }

            if (isHakkinen)
            {
                HideWingNode(frontWingNode, ref frontWingWasActive, ref frontWingHidden);
                ApplyCrushPose();
                ShowNoseCrushSubstitute();
                EnsurePlaying(steam);
            }
        }

        void SpawnWallDebris(Vector3 wp, Vector3 n)
        {
            if (wallDebrisPool == null) return;

            Vector3 along = Vector3.Cross(Vector3.up, n);
            if (along.sqrMagnitude < 1e-6f || !IsFinite(along)) along = Vector3.right;
            along.Normalize();

            float ground = IsFinite(cachedGroundY) ? cachedGroundY : wp.y - 0.45f;
            if (ground > wp.y) ground = wp.y - 0.45f;   // never clamp above the wall point

            var rng = new Lcg(SeedWallDebris ^ SeedHakkinen);
            wallDebris.Clear();

            for (int i = 0; i < WallDebrisCount; i++)
            {
                GameObject go = wallDebrisPool[i];
                if (go == null) continue;

                Vector3 scale = new Vector3(
                    rng.Range(0.18f, 0.42f),
                    rng.Range(0.025f, 0.060f),
                    rng.Range(0.12f, 0.30f));
                MeshRenderer mr = go.GetComponent<MeshRenderer>();
                if (mr != null)
                    mr.sharedMaterial = (i & 1) == 0 ? wallDebrisWhiteMat : wallDebrisRedMat;

                Vector3 p0 = wp
                           + along * rng.Range(-2.6f, 2.6f)
                           + n * rng.Range(0.15f, 0.55f)
                           + Vector3.up * rng.Range(0.25f, 0.95f);
                Vector3 v = n * rng.Range(1.2f, 3.4f)
                          + Vector3.up * rng.Range(1.2f, 3.6f)
                          + along * rng.Range(-1.6f, 1.6f);

                go.transform.localScale = scale;
                go.SetActive(true);
                AddDebrisToList(wallDebris, ref rng, go.transform, p0, v, ground, scale.y * 0.5f);
            }
        }

        void UpdateWallDebris(float wallElapsed)
        {
            float t = Mathf.Max(0f, wallElapsed);
            for (int i = 0; i < wallDebris.Count; i++)
                UpdateOneDebris(wallDebris[i], t);
        }

        void ClearWallDebris()
        {
            if (wallDebrisPool != null)
                for (int i = 0; i < wallDebrisPool.Length; i++)
                    if (wallDebrisPool[i] != null) wallDebrisPool[i].SetActive(false);
            wallDebris.Clear();
        }

        void ClearWallImpactState()
        {
            RestoreCollapsePose();
            HideNoseCrushSubstitute();
            ClearWallDebris();
            StopAndClear(wallDust);
            StopAndClear(wallSparks);
            if (frontWingHidden)
            {
                if (frontWingNode != null)
                    frontWingNode.gameObject.SetActive(frontWingWasActive);
                frontWingHidden = false;
            }
            wallImpactTriggered = false;
            dirty = true;
        }

        void PlayWallDust(Vector3 wp, Vector3 n)
        {
            if (wallDust == null) return;
            wallDust.transform.position = wp + n * 0.30f + Vector3.up * 0.60f;
            Vector3 dir = n + Vector3.up * 0.30f;
            wallDust.transform.rotation = Quaternion.LookRotation(dir.normalized, Vector3.up);
            PlayOneShot(wallDust);
        }

        void PlayWallSparks(Vector3 wp, Vector3 n)
        {
            if (wallSparks == null) return;
            Vector3 dir = n + Vector3.up * 0.25f;
            if (dir.sqrMagnitude < 1e-6f) dir = Vector3.up;
            wallSparks.transform.position = wp + Vector3.up * 0.50f;
            wallSparks.transform.rotation = Quaternion.LookRotation(dir.normalized, Vector3.up);
            PlayOneShot(wallSparks);
        }

        // =====================================================================================
        // Substitutes (torn rear wing + crushed nose)
        // =====================================================================================

        void EnsureSubstituteObjects()
        {
            if (!built || modelRoot == null) return;
            if (wingSubstitute != null && wingSubstitute.transform.parent == modelRoot) return;

            if (wingSubstitute != null)
            {
                wingSubstitute.SetActive(false);
                DestroyRuntime(wingSubstitute);
                wingSubstitute = null;
            }
            if (noseCrushRoot != null)
            {
                noseCrushRoot.SetActive(false);
                DestroyRuntime(noseCrushRoot);
                noseCrushRoot = null;
            }
            BuildSubstitutes();
        }

        void BuildSubstitutes()
        {
            // Torn rear-wing plane at the tail. The single mesh still contains the pristine
            // wing, so this dark, slightly skewed substitute deliberately reads as a broken
            // remnant rather than a replacement wing.
            wingSubstitute = new GameObject("CarDamageWingSubstitute");
            wingSubstitute.transform.SetParent(modelRoot, false);
            wingSubstitute.transform.localPosition = new Vector3(0f, WingLocalY, WingLocalZ);
            wingSubstitute.transform.localRotation = Quaternion.Euler(-5f, 0f, 4f);
            wingSubstitute.transform.localScale = Vector3.one;

            AddRendererChild(wingSubstitute.transform, "WingPlane", wingMesh, wingSubMat,
                Vector3.zero, Quaternion.identity, Vector3.one);
            AddRendererChild(wingSubstitute.transform, "TornFlap", wingMesh, wingSubMat,
                new Vector3(0.38f, 0.015f, 0.055f), Quaternion.Euler(24f, -12f, 28f),
                new Vector3(0.45f, 1f, 1f));
            wingSubstitute.SetActive(false);

            // Crushed front-wing/nose piece pressed onto the road. Parented under the model
            // root so it follows the 0.08 m drop + 3.5 deg pitch + 4 deg roll crush pose.
            noseCrushRoot = new GameObject("CarDamageNoseCrush");
            noseCrushRoot.transform.SetParent(modelRoot, false);
            noseCrushRoot.transform.localPosition = new Vector3(0f, 0.215f, 1.82f);
            noseCrushRoot.transform.localRotation = Quaternion.identity;
            noseCrushRoot.transform.localScale = Vector3.one;

            AddRendererChild(noseCrushRoot.transform, "RedWing", wingMesh, noseRedMat,
                new Vector3(-0.02f, 0f, 0.03f), Quaternion.Euler(6f, 3f, -4f),
                new Vector3(0.82f, 0.8f, 1.25f));
            AddRendererChild(noseCrushRoot.transform, "WhiteWing", wingMesh, noseWhiteMat,
                new Vector3(0.05f, 0.045f, 0.08f), Quaternion.Euler(-4f, 18f, 7f),
                new Vector3(0.62f, 0.7f, 0.9f));
            AddRendererChild(noseCrushRoot.transform, "CarbonStub", shardMesh, shardMats[0],
                new Vector3(0.12f, 0.02f, -0.06f), Quaternion.Euler(0f, 25f, 0f),
                new Vector3(0.45f, 0.10f, 0.55f));
            noseCrushRoot.SetActive(false);
        }

        void ShowNoseCrushSubstitute()
        {
            if (noseCrushRoot == null) return;
            noseCrushRoot.SetActive(true);
            noseCrushVisible = true;
            dirty = true;
        }

        void HideNoseCrushSubstitute()
        {
            if (noseCrushRoot != null) noseCrushRoot.SetActive(false);
            noseCrushVisible = false;
        }

        static GameObject AddRendererChild(Transform parent, string name, Mesh mesh, Material mat,
                                           Vector3 localPos, Quaternion localRot, Vector3 localScale)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.transform.localScale = localScale;
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            return go;
        }

        // =====================================================================================
        // Skid smoke
        // =====================================================================================

        void UpdateSkidSmokeForElapsed(float elapsed)
        {
            if (!isHakkinen) return;

            if (elapsed <= SkidSmokeSeconds)
            {
                SetSkidSmokeActive(true, 1f);
            }
            else if (elapsed <= SkidSmokeClearSeconds)
            {
                // Stop emitting at the end of the locked-tire window; let the last puffs fade.
                if (skidActive && skidEmitting) StopSkidSmoke(false);
            }
            else if (skidActive)
            {
                StopSkidSmoke(true);
            }
        }

        void StopSkidSmoke(bool clear)
        {
            if (skidSmoke != null)
            {
                for (int i = 0; i < skidSmoke.Length; i++)
                {
                    ParticleSystem ps = skidSmoke[i];
                    if (ps == null) continue;
                    if (clear) StopAndClear(ps);
                    else ps.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                }
            }

            skidEmitting = false;
            if (clear) skidActive = false;
            dirty = true;
        }

        void ApplySkidIntensity(float intensity)
        {
            if (skidSmoke == null) return;
            float i = Mathf.Clamp(intensity, 0f, 2f);
            for (int n = 0; n < skidSmoke.Length; n++)
            {
                ParticleSystem ps = skidSmoke[n];
                if (ps == null) continue;
                var em = ps.emission;
                em.rateOverTimeMultiplier = Mathf.Clamp(i, 0.35f, 2f);
                var main = ps.main;
                main.startSizeMultiplier = 0.85f + 0.15f * Mathf.Clamp01(i);
            }
        }

        // =====================================================================================
        // Particle systems
        // =====================================================================================

        void EnsureBuilt()
        {
            if (built)
            {
                EnsureSubstituteObjects();
                return;
            }
            built = true;

            shardMesh = BuildShardMesh();
            wingMesh = BuildWingMesh();
            puffMesh = BuildPuffMesh();

            shardMats = new Material[4];
            shardMats[0] = MakeHologramMaterial(ShardCarbon, 0.9f);
            shardMats[1] = MakeHologramMaterial(ShardWhite, 1.5f);
            shardMats[2] = MakeHologramMaterial(ShardGreen, 1.7f);
            shardMats[3] = MakeHologramMaterial(ShardRed, 1.8f);

            wingSubMat = MakeHologramMaterial(WingDark, 1.5f, 20f, 3f, 0.02f);
            wingFragMat = MakeHologramMaterial(WingDark * 1.25f, 1.8f, 20f, 3f, 0.02f);
            noseRedMat = MakeHologramMaterial(NoseRed, 1.8f);
            noseWhiteMat = MakeHologramMaterial(NoseWhite, 1.3f);
            wallDebrisWhiteMat = MakeHologramMaterial(new Color(0.92f, 0.92f, 0.88f), 1.6f);
            wallDebrisRedMat = MakeHologramMaterial(new Color(0.80f, 0.09f, 0.10f), 1.8f);

            skidSmokeMat = MakeHologramMaterial(SkidWhite, 1.30f, 6f, 1.2f, 0.00f);
            wallDustMat = MakeHologramMaterial(WallDustGrey, 1.05f, 5f, 1.0f, 0.00f);
            steamMat = MakeHologramMaterial(SteamTint, 1.10f, 10f, 2f, 0.02f);
            engineSmokeMat = MakeHologramMaterial(EngineTint, 0.80f, 8f, 1.5f, 0.01f);
            sparkMat = MakeNeonMaterial(SparkTint, 2.4f, 3.2f);
            scrapeMat = MakeNeonMaterial(ScrapeTint, 2.0f, 2.8f);

            effectsRoot = new GameObject("CarDamageFX");
            effectsRoot.transform.SetParent(transform, false);

            skidSmoke = new ParticleSystem[SkidWheelOffsets.Length];
            for (int i = 0; i < skidSmoke.Length; i++)
                skidSmoke[i] = BuildSkidSmoke(i, skidSmokeMat);

            engineSmoke = BuildEngineSmoke(engineSmokeMat);
            steam = BuildSteam(steamMat);
            scrapeSparks = BuildScrapeSparks(scrapeMat);

            BuildDebrisPool();

            wallDust = BuildWallDust(wallDustMat);
            wallSparks = BuildWallSparks(sparkMat);

            EnsureSubstituteObjects();
        }

        ParticleSystem CreateSystem(string name, Material mat, Transform parent)
        {
            var go = new GameObject(name);
            Transform p = parent != null ? parent : (effectsRoot != null ? effectsRoot.transform : transform);
            go.transform.SetParent(p, false);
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

        ParticleSystem BuildSkidSmoke(int index, Material mat)
        {
            var ps = CreateSystem("SkidSmoke" + (index + 1), mat, effectsRoot.transform);
            var main = ps.main;
            main.duration = 5f;
            main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.35f, 2.45f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.15f, 0.55f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.95f, 2.20f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, 6.283f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.95f, 0.95f, 0.93f), new Color(0.72f, 0.74f, 0.74f));
            main.gravityModifier = -0.02f;   // slow rise, like hot rubber smoke
            main.maxParticles = 72;

            var em = ps.emission;
            em.enabled = true;
            em.rateOverTime = 18f;

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.22f;

            var sol = ps.sizeOverLifetime;
            sol.enabled = true;
            sol.size = new ParticleSystem.MinMaxCurve(1f, GrowShrinkCurve(0.50f, 1.55f));

            var rot = ps.rotationOverLifetime;
            rot.enabled = true;
            rot.z = new ParticleSystem.MinMaxCurve(-0.25f, 0.25f);

            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Mesh;
            r.mesh = puffMesh;

            ps.transform.localPosition = SkidWheelOffsets[index];
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        ParticleSystem BuildEngineSmoke(Material mat)
        {
            var ps = CreateSystem("DamageEngineSmoke", mat, effectsRoot.transform);
            var main = ps.main;
            main.duration = 5f;
            main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.0f, 1.9f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.15f, 0.50f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.24f, 0.55f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, 6.283f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.82f, 0.85f, 0.88f), new Color(0.58f, 0.62f, 0.66f));
            main.gravityModifier = -0.06f;
            main.maxParticles = 28;

            var em = ps.emission;
            em.enabled = true;
            em.rateOverTime = 2.5f;          // minimal: the locked-tire smoke dominates

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.12f;

            var sol = ps.sizeOverLifetime;
            sol.enabled = true;
            sol.size = new ParticleSystem.MinMaxCurve(1f, GrowShrinkCurve(0.30f, 1.25f));

            var rot = ps.rotationOverLifetime;
            rot.enabled = true;
            rot.z = new ParticleSystem.MinMaxCurve(-0.4f, 0.4f);

            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Mesh;
            r.mesh = puffMesh;

            ps.transform.localPosition = new Vector3(0f, 0.55f, -0.55f);
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        ParticleSystem BuildSteam(Material mat)
        {
            var ps = CreateSystem("DamageNoseSteam", mat, effectsRoot.transform);
            var main = ps.main;
            main.duration = 5f;
            main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.0f, 1.9f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.35f, 0.95f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.15f, 0.40f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, 6.283f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.96f, 0.98f, 1f), new Color(0.72f, 0.80f, 0.88f));
            main.gravityModifier = -0.08f;
            main.maxParticles = 28;

            var em = ps.emission;
            em.enabled = true;
            em.rateOverTime = 4f;            // faint white radiator wisp

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.08f;

            var sol = ps.sizeOverLifetime;
            sol.enabled = true;
            sol.size = new ParticleSystem.MinMaxCurve(1f, GrowShrinkCurve(0.30f, 1.30f));

            var rot = ps.rotationOverLifetime;
            rot.enabled = true;
            rot.z = new ParticleSystem.MinMaxCurve(-0.5f, 0.5f);

            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Mesh;
            r.mesh = puffMesh;

            // Nose of the car: local +Z is forward, wheel bottom is y=0.
            ps.transform.localPosition = new Vector3(0f, 0.30f, 1.55f);
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        ParticleSystem BuildScrapeSparks(Material mat)
        {
            // One short, pale rear scrape when the Schumacher wing leaves the car. Kept small so
            // it never competes with the white smoke / wall dust.
            var ps = CreateSystem("DamageRearScrape", mat, effectsRoot.transform);
            var main = ps.main;
            main.duration = 0.35f;
            main.loop = false;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.15f, 0.40f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(2f, 6f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.02f, 0.05f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1f, 0.92f, 0.75f), new Color(1f, 0.62f, 0.30f));
            main.gravityModifier = 1.1f;
            main.maxParticles = 40;

            var em = ps.emission;
            em.enabled = true;
            em.rateOverTime = 0f;
            em.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)14) });

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 45f;
            shape.radius = 0.10f;

            // Cone emits along local +Z: aim it backwards and slightly down from the tail.
            ps.transform.localRotation = Quaternion.Euler(20f, 180f, 0f);

            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch;
            r.velocityScale = 0.05f;
            r.lengthScale = 1.8f;

            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        ParticleSystem BuildWallDust(Material mat)
        {
            var ps = CreateSystem("WallDust", mat, poolRoot != null ? poolRoot.transform : null);
            var main = ps.main;
            main.duration = 0.6f;
            main.loop = false;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.25f, 2.60f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.50f, 2.10f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.95f, 2.50f);   // large, dominant
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, 6.283f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.88f, 0.88f, 0.86f), new Color(0.62f, 0.63f, 0.63f));
            main.gravityModifier = -0.03f;
            main.maxParticles = 72;

            var em = ps.emission;
            em.enabled = true;
            em.rateOverTime = 0f;
            em.SetBursts(new[]
            {
                new ParticleSystem.Burst(0.00f, (short)28),
                new ParticleSystem.Burst(0.12f, (short)16),
                new ParticleSystem.Burst(0.30f, (short)10)
            });

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 80f;
            shape.radius = 0.55f;

            var sol = ps.sizeOverLifetime;
            sol.enabled = true;
            sol.size = new ParticleSystem.MinMaxCurve(1f, GrowShrinkCurve(0.55f, 1.40f));

            var rot = ps.rotationOverLifetime;
            rot.enabled = true;
            rot.z = new ParticleSystem.MinMaxCurve(-0.30f, 0.30f);

            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Mesh;
            r.mesh = puffMesh;

            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        ParticleSystem BuildWallSparks(Material mat)
        {
            // Restrained metal scrape: 40 thin streaks, 0.45 s total, no fireball.
            var ps = CreateSystem("WallSparks", mat, poolRoot != null ? poolRoot.transform : null);
            var main = ps.main;
            main.duration = WallSparkSeconds;
            main.loop = false;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.18f, 0.45f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(2.5f, 8f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.020f, 0.055f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1f, 0.94f, 0.80f), new Color(1f, 0.55f, 0.22f));
            main.gravityModifier = 1.25f;
            main.maxParticles = 64;

            var em = ps.emission;
            em.enabled = true;
            em.rateOverTime = 0f;
            em.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)40) });

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 62f;
            shape.radius = 0.18f;

            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch;
            r.velocityScale = 0.05f;
            r.lengthScale = 2.0f;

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

        static Material MakeHologramMaterial(Color color, float intensity,
                                             float scanDensity = 150f, float scanSpeed = 11f,
                                             float flicker = 0.05f)
        {
            Shader shader = Shader.Find("GhostLap/Hologram");
            if (shader == null)
            {
                Debug.LogWarning("[CarDamageVisual] GhostLap/Hologram missing — damage material " +
                                 "falls back to the renderer default.");
                return null;
            }

            var mat = new Material(shader);
            mat.SetColor("_Color", color);
            mat.SetFloat("_Intensity", intensity);
            mat.SetFloat("_ScanSpeed", scanSpeed);
            mat.SetFloat("_ScanDensity", scanDensity);
            mat.SetFloat("_Flicker", flicker);
            return mat;
        }

        static Material MakeNeonMaterial(Color color, float intensity, float flow)
        {
            Shader shader = Shader.Find("GhostLap/NeonRibbon");
            if (shader == null)
            {
                Debug.LogWarning("[CarDamageVisual] GhostLap/NeonRibbon missing — sparks keep " +
                                 "the default particle material.");
                return null;
            }

            var mat = new Material(shader);
            mat.SetColor("_Color", color);
            mat.SetFloat("_Intensity", intensity);
            mat.SetFloat("_FlowSpeed", flow);
            mat.SetFloat("_Softness", 0.6f);
            mat.SetFloat("_Fade", 1f);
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
        // Procedural meshes (Shard = faceted chunk, Wing = thin plate + endplates,
        // Puff = low-poly ball)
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
            // 1.6 m span, ~0.34 m chord, 0.05 m main-plane thickness, 0.10 m overall with the
            // shallow endplates (requirement: 1.5-1.7 m span, 0.05-0.1 m thick).
            AddWingQuad(verts, tris,
                new Vector3(-0.80f, -0.025f, -0.16f), new Vector3(0.80f, -0.025f, -0.18f),
                new Vector3(0.80f, 0.025f, 0.18f), new Vector3(-0.80f, 0.025f, 0.16f), 0.025f);
            AddBox(verts, tris, new Vector3(-0.83f, -0.05f, -0.18f), new Vector3(-0.77f, 0.05f, 0.18f));
            AddBox(verts, tris, new Vector3(0.77f, -0.05f, -0.18f), new Vector3(0.83f, 0.05f, 0.18f));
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
            // Six independent quads => flat normals.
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

        static void DestroyRuntime(Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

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
