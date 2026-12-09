using UnityEngine;

namespace GhostLap
{
    /// <summary>
    /// Full-lap 1:1 driver POV inside Mika Häkkinen's #2 F3 car along the Guia Circuit.
    /// Drives dioramaRoot directly around the stationary head origin (safe on Rokid 3DoF/OpenXR
    /// rigs), hides all neon ribbons/trails, and feeds only speed/throttle/brake to the HUD.
    /// </summary>
    public class DriverMode : MonoBehaviour
    {
        // Eye sits inside Häkkinen's cockpit right below the roll hoop looking over the nosecone.
        const float CockpitEyeHeightOffset = 0.56f;
        const float CockpitEyeForwardOffset = -0.30f;
        const float LookAheadMeters = 8f;

        const int MirrorSubmeshIndex = 43; // 43_MAT_MIRROR
        const int MirrorTexWidth = 320;
        const int MirrorTexHeight = 128;

        bool _active;
        float _lapTime;
        float _displayThrottle;
        float _displayBrake;
        Vector3 _headOrigin;
        Vector3 _forwardDir = Vector3.forward;
        CarWheelRig _wheelRig;
        Camera _mirrorCam;
        RenderTexture _mirrorRT;
        Material _mirrorMat;
        int _mirrorFrame;

        AppController app => AppController.I;
        public bool IsActive => _active;
        public float CurrentLapTime => _lapTime;

        public void Enter()
        {
            if (app == null || app.track == null || app.clip == null || app.dioramaRoot == null)
            {
                Debug.LogWarning("[DriverMode] Missing track/clip/dioramaRoot — cannot enter driver POV.");
                return;
            }

            if (app.narration != null) app.narration.StopAll();
            if (app.hud != null)
            {
                app.hud.SetSubtitle("", "");
                app.hud.SetTelemetryVisible(false);
                app.hud.ShowMode(4);
            }

            foreach (var b in FindObjectsOfType<Beacon>(true))
                if (b != null) b.SetVisible(false);

            SetNeonRibbons(false);

            var tm = app.theater;
            if (tm != null)
            {
                if (tm.trailA != null) tm.trailA.enabled = false;
                if (tm.trailB != null) tm.trailB.enabled = false;
                if (tm.carMeshA != null) tm.carMeshA.SetActive(false);
                if (tm.carA != null)
                {
                    tm.carA.Playing = false;
                    tm.carA.gameObject.SetActive(false);
                }
                if (tm.carB != null)
                {
                    tm.carB.Playing = false;
                    tm.carB.TimeScale = 1f;
                    tm.carB.gameObject.SetActive(true);
                }
                if (tm.carMeshB != null) tm.carMeshB.SetActive(true);
                if (tm.damageB != null)
                {
                    tm.damageB.SetSkidSmokeActive(false, 0f);
                    tm.damageB.ResetDamage();
                }
                if (tm.carB != null)
                {
                    var ga = tm.carB.GetComponent<GhostAudio>();
                    if (ga != null) ga.SetCockpitMode(true);
                    EnsureWheelRig(tm.carB);
                    EnsureRearMirror(tm.carB);
                }
            }

            if (app.overview != null && app.overview.trail != null)
                app.overview.trail.enabled = false;

            if (app.locomotion != null)
            {
                app.locomotion.StopOrbit(false);
                app.locomotion.ClearFollowTarget(false);
                app.locomotion.SetWorldFloorY(null);
                app.locomotion.ResetOffset();
                app.locomotion.SetProfile(0f, 0f, 0f, false, -1.2f, 10f);
                app.locomotion.SetTurnProfile(0f, false);
            }

#if UNITY_EDITOR
            var hr = app.cameraHead != null ? app.cameraHead.GetComponent<EditorHeadRotator>() : null;
            if (hr != null) hr.SetPreviewLook(0f, 0f);
#endif
            if (app.input != null) app.input.ResetPointerZero();

            CaptureViewAnchor();
            app.dioramaRoot.localScale = Vector3.one;
            _lapTime = 0f;
            _displayThrottle = 0f;
            _displayBrake = 0f;
            _active = true;
            ApplyFrame(0f, true);
        }

        public void Exit()
        {
            _active = false;
            _displayThrottle = 0f;
            _displayBrake = 0f;
            var tm = app != null ? app.theater : null;
            if (tm != null)
            {
                if (tm.carMeshB != null) tm.carMeshB.SetActive(false);
                if (tm.carB != null)
                {
                    var ga = tm.carB.GetComponent<GhostAudio>();
                    if (ga != null) ga.SetCockpitMode(false);
                    tm.carB.Playing = false;
                    tm.carB.gameObject.SetActive(false);
                }
                if (_wheelRig != null) _wheelRig.ResetPose();
                if (tm.trailA != null) tm.trailA.enabled = false;
                if (tm.trailB != null) tm.trailB.enabled = false;
            }
            SetNeonRibbons(true);
            if (app != null && app.hud != null)
                app.hud.SetDriverTelemetry(0f, 0f, 0f);
        }

        public void RecenterInFront(Quaternion headYaw)
        {
            if (!_active) return;
            _headOrigin = app != null && app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            Vector3 fwd = Vector3.ProjectOnPlane(headYaw * Vector3.forward, Vector3.up);
            _forwardDir = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
            ApplyFrame(_lapTime, true);
        }

        void LateUpdate()
        {
            if (!_active || app == null || app.clip == null) return;
            _lapTime = Mathf.Repeat(_lapTime + Time.deltaTime, Mathf.Max(0.1f, app.clip.TotalTime));
            ApplyFrame(_lapTime, false);
        }

        public static void ComputeDriverPedals(float speedMs, float axMs2, out float throttle01, out float brake01)
        {
            // Thresholds cover rolling/engine drag so coasting/braking stays clean while flat-out
            // top-speed straights (where net ax ≈ 0 against aerodynamic drag) show full throttle.
            if (axMs2 < -1.2f)
            {
                throttle01 = 0f;
                brake01 = Mathf.Clamp01((-axMs2 - 1.2f) / 24f);
            }
            else
            {
                float dragAccel = 0.00055f * speedMs * speedMs + 0.35f;
                float accelCap = Mathf.Max(2.4f, 6.5f - 0.055f * speedMs);
                throttle01 = Mathf.Clamp01((axMs2 + dragAccel) / accelCap);
                brake01 = 0f;
            }
        }

        void ApplyFrame(float t, bool snapPedals = false)
        {
            var track = app.track;
            var clip = app.clip;
            var diorama = app.dioramaRoot;
            var carB = app.theater != null ? app.theater.carB : null;
            if (track == null || clip == null || diorama == null) return;

            clip.Sample(t, out float s, out float v, out float ax, out _);

            Vector3 carFwdLocal = track.GetTangent(s);
            carFwdLocal.y = 0f;
            if (carFwdLocal.sqrMagnitude < 1e-6f) carFwdLocal = Vector3.forward;
            carFwdLocal.Normalize();

            float sAhead = Mathf.Repeat(s + LookAheadMeters, Mathf.Max(1f, track.totalLength));
            Vector3 lookTanLocal = track.GetTangent(sAhead);
            lookTanLocal.y = 0f;
            if (lookTanLocal.sqrMagnitude < 1e-6f) lookTanLocal = carFwdLocal;
            lookTanLocal.Normalize();

            float yaw = Vector3.SignedAngle(carFwdLocal, _forwardDir, Vector3.up);
            Quaternion targetRot = Quaternion.Euler(0f, yaw, 0f);

            float ride = carB != null ? carB.rideHeight : 0.35f;
            Vector3 eyeLocal = track.GetPosition(s)
                             + Vector3.up * (ride + CockpitEyeHeightOffset)
                             + carFwdLocal * CockpitEyeForwardOffset;

            Vector3 headPos = app.cameraHead != null ? app.cameraHead.position : _headOrigin;
            diorama.localScale = Vector3.one;
            diorama.rotation = targetRot;
            diorama.position = headPos - targetRot * eyeLocal;

            if (carB != null)
            {
                carB.speed = v;
                carB.PlaceAtArc(s, 0f);
                carB.SnapAttitude();
                if (_wheelRig != null)
                {
                    float turnDeg = Vector3.SignedAngle(carFwdLocal, lookTanLocal, Vector3.up);
                    _wheelRig.UpdateAnimation(v, turnDeg * 1.6f, Time.deltaTime);
                }
            }

            if (_mirrorCam != null)
            {
                _mirrorFrame++;
                if (snapPedals || (_mirrorFrame & 1) == 0)
                    _mirrorCam.Render();
            }

            if (app.hud != null)
            {
                ComputeDriverPedals(v, ax, out float rawThrottle, out float rawBrake);
                if (snapPedals)
                {
                    _displayThrottle = rawThrottle;
                    _displayBrake = rawBrake;
                }
                else
                {
                    float k = 1f - Mathf.Exp(-14f * Time.deltaTime);
                    _displayThrottle = Mathf.Lerp(_displayThrottle, rawThrottle, k);
                    _displayBrake = Mathf.Lerp(_displayBrake, rawBrake, k);
                }
                app.hud.SetDriverTelemetry(v * 3.6f, _displayThrottle, _displayBrake);
            }
        }

        void EnsureWheelRig(GhostCar carB)
        {
            if (_wheelRig != null && _wheelRig.IsInitialized) return;
            Transform model = carB.transform.Find("Mesh/CarB_Hakkinen_Textured/Model");
            if (model == null)
            {
                var mf = carB.GetComponentInChildren<MeshFilter>(true);
                if (mf != null) model = mf.transform;
            }
            if (model == null) return;
            _wheelRig = model.GetComponent<CarWheelRig>();
            if (_wheelRig == null) _wheelRig = model.gameObject.AddComponent<CarWheelRig>();
            _wheelRig.Initialize();
        }

        void EnsureRearMirror(GhostCar carB)
        {
            if (_mirrorCam == null)
            {
                if (_mirrorRT == null)
                {
                    _mirrorRT = new RenderTexture(MirrorTexWidth, MirrorTexHeight, 16, RenderTextureFormat.Default)
                    {
                        name = "DriverRearMirrorRT",
                        wrapMode = TextureWrapMode.Repeat,
                        filterMode = FilterMode.Bilinear,
                        hideFlags = HideFlags.DontSave
                    };
                    _mirrorRT.Create();
                }

                var camGo = new GameObject("MirrorCamera");
                camGo.transform.SetParent(carB.transform, false);
                camGo.transform.localPosition = new Vector3(0f, 0.72f, -0.35f);
                camGo.transform.localRotation = Quaternion.Euler(2f, 180f, 0f);
                _mirrorCam = camGo.AddComponent<Camera>();
                _mirrorCam.enabled = false;
                _mirrorCam.targetTexture = _mirrorRT;
                _mirrorCam.fieldOfView = 52f;
                _mirrorCam.nearClipPlane = 0.25f;
                _mirrorCam.farClipPlane = 260f;
                _mirrorCam.stereoTargetEye = StereoTargetEyeMask.None;
                _mirrorCam.clearFlags = CameraClearFlags.SolidColor;
                _mirrorCam.backgroundColor = new Color(0.18f, 0.22f, 0.28f, 1f);
                int uiLayer = LayerMask.NameToLayer("UI");
                if (uiLayer >= 0) _mirrorCam.cullingMask &= ~(1 << uiLayer);
            }

            Transform model = carB.transform.Find("Mesh/CarB_Hakkinen_Textured/Model");
            var mr = model != null ? model.GetComponent<MeshRenderer>() : carB.GetComponentInChildren<MeshRenderer>(true);
            if (mr == null) return;

            var mats = mr.sharedMaterials;
            if (mats == null || MirrorSubmeshIndex >= mats.Length) return;

            if (_mirrorMat == null)
            {
                Shader sh = Shader.Find("GhostLap/UnlitTextureBoost") ?? Shader.Find("Unlit/Texture");
                if (sh == null) return;
                _mirrorMat = new Material(sh) { name = "43_MAT_MIRROR (live)", hideFlags = HideFlags.DontSave };
                _mirrorMat.SetTexture("_MainTex", _mirrorRT);
                if (_mirrorMat.HasProperty("_Boost")) _mirrorMat.SetFloat("_Boost", 1.05f);
                if (_mirrorMat.HasProperty("_Color")) _mirrorMat.SetColor("_Color", new Color(0.88f, 0.94f, 1.0f, 1f));
            }
            if (mats[MirrorSubmeshIndex] != _mirrorMat)
            {
                mats[MirrorSubmeshIndex] = _mirrorMat;
                mr.sharedMaterials = mats;
            }
        }

        void OnDestroy()
        {
            if (_mirrorCam != null) Destroy(_mirrorCam.gameObject);
            if (_mirrorMat != null) Destroy(_mirrorMat);
            if (_mirrorRT != null) { _mirrorRT.Release(); Destroy(_mirrorRT); }
        }

        void CaptureViewAnchor()
        {
            _headOrigin = app != null && app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            Vector3 fwd = app != null && app.cameraHead != null
                ? Vector3.ProjectOnPlane(app.cameraHead.forward, Vector3.up)
                : Vector3.forward;
            _forwardDir = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
        }

        void SetNeonRibbons(bool active)
        {
            if (app == null || app.dioramaRoot == null) return;
            foreach (var n in new[] { "NeonCenterline", "NeonEdgeLeft", "NeonEdgeRight" })
            {
                var child = app.dioramaRoot.Find(n);
                if (child != null) child.gameObject.SetActive(active);
            }
        }
    }
}
