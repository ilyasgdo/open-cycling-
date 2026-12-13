using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;

namespace Velo.Presentation.Pooling
{
    /// <summary>
    /// Passive 3D observer for a single pooled rider avatar (Sprint D V3 Articulated Rig).
    /// Reads pure simulation state and drives:
    /// - Real wheel spin synced to SpeedMps / wheelRadius
    /// - Crankset &amp; articulated upper/lower legs synced to CadenceRpm
    /// - Corner lean angle + out-of-saddle climb/sprint bike rocking
    /// - Smooth posture transitions (Seated / Out-of-Saddle / Aero Supertuck)
    /// - Brake/night tail light visibility
    /// Strictly 0 B GC Alloc per frame!
    /// </summary>
    public sealed class RiderVisualObserver : MonoBehaviour
    {
        private const float WheelRadiusMeters = 0.34f;
        private const float CrankRadiusMeters = 0.17f;

        private static readonly int BaseColorPropId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorPropId = Shader.PropertyToID("_Color");
        private static readonly Color[] WorldTourTeamJerseys = new[]
        {
            new Color(0.98f, 0.42f, 0.08f, 1f), // Local Player Pro Orange (index 0)
            new Color(0.97f, 0.80f, 0.10f, 1f), // Tour Yellow Leader
            new Color(0.11f, 0.56f, 0.94f, 1f), // Sky / Pro Blue
            new Color(0.86f, 0.16f, 0.20f, 1f), // Crimson Red
            new Color(0.10f, 0.68f, 0.36f, 1f), // Sprint Green
            new Color(0.16f, 0.22f, 0.42f, 1f), // Deep Navy
            new Color(0.56f, 0.24f, 0.78f, 1f), // Pro Violet
            new Color(0.08f, 0.64f, 0.64f, 1f), // Bianchi Celeste / Teal
            new Color(0.92f, 0.93f, 0.95f, 1f)  // Pearl White
        };

        public static Color LocalPlayerJerseyColor = new Color(0.98f, 0.42f, 0.08f, 1f);
        public static Color LocalPlayerFrameColor = new Color(0.11f, 0.13f, 0.17f, 1f);

        private Transform _cachedTransform;
        private Transform _bikeBodyPivot;
        private Transform _frontWheelSpin;
        private Transform _rearWheelSpin;
        private Transform _crankPivot;
        private Transform _riderHips;
        private Transform _leftThighPivot;
        private Transform _leftShinPivot;
        private Transform _rightThighPivot;
        private Transform _rightShinPivot;
        private Transform _riderUpperBody;
        private GameObject _tailLightObj;
        private Renderer[] _jerseyRenderers;
        private Renderer[] _frameRenderers;
        private MaterialPropertyBlock _jerseyMpb;
        private MaterialPropertyBlock _frameMpb;

        private Vector3 _seatedHipsLocalPos;
        private Vector3 _seatedTorsoLocalPos;
        private float _wheelAngleDeg;
        private float _crankAngleRad;
        private float _outOfSaddleBlend;
        private float _supertuckBlend;
        private uint _boundRiderId;
        private bool _isActiveInPool;
        private bool _rigCached;

        public uint BoundRiderId => _boundRiderId;
        public bool IsActiveInPool => _isActiveInPool;

        private void Awake()
        {
            CacheRigHierarchy();
        }

        private void CacheRigHierarchy()
        {
            if (_rigCached) return;
            _rigCached = true;
            _cachedTransform = transform;

            _bikeBodyPivot = FindChildRecursive(_cachedTransform, "BikeBodyPivot");
            _frontWheelSpin = FindChildRecursive(_cachedTransform, "FrontWheelSpin");
            _rearWheelSpin = FindChildRecursive(_cachedTransform, "RearWheelSpin");
            _crankPivot = FindChildRecursive(_cachedTransform, "CrankPivot");
            _riderHips = FindChildRecursive(_cachedTransform, "RiderHips");
            _leftThighPivot = FindChildRecursive(_cachedTransform, "LeftThighPivot");
            _leftShinPivot = FindChildRecursive(_cachedTransform, "LeftShinPivot");
            _rightThighPivot = FindChildRecursive(_cachedTransform, "RightThighPivot");
            _rightShinPivot = FindChildRecursive(_cachedTransform, "RightShinPivot");
            _riderUpperBody = FindChildRecursive(_cachedTransform, "RiderUpperBody");

            Transform tail = FindChildRecursive(_cachedTransform, "TailLight");
            if (tail != null) _tailLightObj = tail.gameObject;

            if (_riderHips != null) _seatedHipsLocalPos = _riderHips.localPosition;
            if (_riderUpperBody != null)
            {
                _seatedTorsoLocalPos = _riderUpperBody.localPosition;
                // Cache jersey sub-part renderers once so team jersey recoloring in Bind() is strictly 0 B GC!
                Renderer[] allUpper = _riderUpperBody.GetComponentsInChildren<Renderer>(true);
                int jCount = 0;
                for (int i = 0; i < allUpper.Length; i++)
                {
                    string n = allUpper[i].name;
                    if (n.StartsWith("Jersey") || n == "Torso" || n == "Shoulders" || n == "HelmetAccent")
                        jCount++;
                }
                _jerseyRenderers = new Renderer[jCount];
                int k = 0;
                for (int i = 0; i < allUpper.Length; i++)
                {
                    string n = allUpper[i].name;
                    if (n.StartsWith("Jersey") || n == "Torso" || n == "Shoulders" || n == "HelmetAccent")
                        _jerseyRenderers[k++] = allUpper[i];
                }
                _jerseyMpb = new MaterialPropertyBlock();
            }

            if (_bikeBodyPivot != null)
            {
                Renderer[] allBike = _bikeBodyPivot.GetComponentsInChildren<Renderer>(true);
                int fCount = 0;
                for (int i = 0; i < allBike.Length; i++)
                {
                    if (IsBikeFramePartName(allBike[i].name)) fCount++;
                }
                _frameRenderers = new Renderer[fCount];
                int fk = 0;
                for (int i = 0; i < allBike.Length; i++)
                {
                    if (IsBikeFramePartName(allBike[i].name)) _frameRenderers[fk++] = allBike[i];
                }
                _frameMpb = new MaterialPropertyBlock();
            }
        }

        private static bool IsBikeFramePartName(string n)
        {
            return n == "DownTube" || n == "TopTube" || n == "SeatTube"
                || n == "HeadTube" || n == "ForkL" || n == "ForkR"
                || n == "ChainstayL" || n == "ChainstayR"
                || n == "SeatstayL" || n == "SeatstayR";
        }

        private static Transform FindChildRecursive(Transform root, string targetName)
        {
            if (root == null) return null;
            int count = root.childCount;
            for (int i = 0; i < count; i++)
            {
                Transform child = root.GetChild(i);
                if (child.name == targetName) return child;
                Transform nested = FindChildRecursive(child, targetName);
                if (nested != null) return nested;
            }
            return null;
        }

        public void Bind(uint riderId)
        {
            CacheRigHierarchy();
            _boundRiderId = riderId;
            // Desynchronize pedaling phases across the peloton so 100 riders look organic
            _crankAngleRad = (riderId * 1.17f) % (math.PI * 2.0f);
            // Give peloton riders authentic WorldTour team jersey variety (local riderId 1 uses live Garage custom kit!)
            ApplyTeamAndCustomColors(riderId);
            if (!_isActiveInPool)
            {
                _isActiveInPool = true;
                gameObject.SetActive(true);
            }
        }

        public void ApplyTeamAndCustomColors(uint riderId)
        {
            if (_jerseyRenderers != null && _jerseyRenderers.Length > 0 && _jerseyMpb != null)
            {
                Color teamCol = riderId <= 1u
                    ? LocalPlayerJerseyColor
                    : WorldTourTeamJerseys[1 + (int)((riderId - 2u) % (uint)(WorldTourTeamJerseys.Length - 1))];
                _jerseyMpb.SetColor(BaseColorPropId, teamCol);
                _jerseyMpb.SetColor(ColorPropId, teamCol);
                for (int i = 0; i < _jerseyRenderers.Length; i++)
                {
                    if (_jerseyRenderers[i] != null) _jerseyRenderers[i].SetPropertyBlock(_jerseyMpb);
                }
            }

            if (_frameRenderers != null && _frameRenderers.Length > 0 && _frameMpb != null)
            {
                Color frameCol = riderId <= 1u
                    ? LocalPlayerFrameColor
                    : ((riderId % 3u == 0u) ? new Color(0.76f, 0.14f, 0.18f, 1f) : new Color(0.11f, 0.13f, 0.17f, 1f));
                _frameMpb.SetColor(BaseColorPropId, frameCol);
                _frameMpb.SetColor(ColorPropId, frameCol);
                for (int i = 0; i < _frameRenderers.Length; i++)
                {
                    if (_frameRenderers[i] != null) _frameRenderers[i].SetPropertyBlock(_frameMpb);
                }
            }
        }

        public void Unbind()
        {
            _boundRiderId = 0;
            if (_isActiveInPool)
            {
                _isActiveInPool = false;
                gameObject.SetActive(false);
            }
        }

        public void ApplyPose(in float3 worldPos, in float3 forward, in float3 up, in RiderSimState state)
        {
            CacheRigHierarchy();

            _cachedTransform.position = new Vector3(worldPos.x, worldPos.y, worldPos.z);

            Vector3 fwd = new Vector3(forward.x, forward.y, forward.z);
            Vector3 upVec = new Vector3(up.x, up.y, up.z);
            if (fwd.sqrMagnitude > 1e-6f)
            {
                Quaternion baseRot = Quaternion.LookRotation(fwd, upVec);
                if (math.abs(state.LeanAngleRad) > 0.001f)
                {
                    float leanDeg = state.LeanAngleRad * Mathf.Rad2Deg;
                    _cachedTransform.rotation = baseRot * Quaternion.Euler(0.0f, 0.0f, leanDeg);
                }
                else
                {
                    _cachedTransform.rotation = baseRot;
                }
            }

            float dt = math.clamp(Time.deltaTime, 0.001f, 0.05f);
            bool isSupertuck = (state.PostureFlags & RiderPostureFlags.Supertuck) != 0;
            bool isBraking = (state.PostureFlags & RiderPostureFlags.Braking) != 0;
            bool isOutOfSaddle = !isSupertuck && (
                (state.PostureFlags & RiderPostureFlags.OutOfSaddle) != 0
                || (state.Grade >= 0.06f && state.PowerWatts >= 180.0f)
                || state.PowerWatts >= 500.0f);

            // Smooth posture transitions (0 B GC)
            float blendRate = math.saturate(dt * 6.0f);
            _outOfSaddleBlend = math.lerp(_outOfSaddleBlend, isOutOfSaddle ? 1.0f : 0.0f, blendRate);
            _supertuckBlend = math.lerp(_supertuckBlend, isSupertuck ? 1.0f : 0.0f, blendRate);

            // 1. Wheel rotation synced to exact linear velocity (v / R)
            if (state.SpeedMps > 0.05f)
            {
                float wheelDeltaDeg = (state.SpeedMps / WheelRadiusMeters) * Mathf.Rad2Deg * dt;
                _wheelAngleDeg = (_wheelAngleDeg + wheelDeltaDeg) % 360.0f;
                Quaternion wheelRot = Quaternion.Euler(_wheelAngleDeg, 0.0f, 0.0f);
                if (_frontWheelSpin != null) _frontWheelSpin.localRotation = wheelRot;
                if (_rearWheelSpin != null) _rearWheelSpin.localRotation = wheelRot;
            }

            // 2. Crankset & articulated legs synced to exact CadenceRpm
            float effectiveRpm = isSupertuck ? 0.0f : math.max(0.0f, state.CadenceRpm);
            if (effectiveRpm > 1.0f)
            {
                float crankOmega = (effectiveRpm / 60.0f) * (math.PI * 2.0f);
                _crankAngleRad = (_crankAngleRad + crankOmega * dt) % (math.PI * 2.0f);
            }

            if (_crankPivot != null)
            {
                _crankPivot.localRotation = Quaternion.Euler(_crankAngleRad * Mathf.Rad2Deg, 0.0f, 0.0f);
            }

            // Articulated left/right leg kinematics (thigh pitch + knee flexion)
            UpdateArticulatedLeg(_leftThighPivot, _leftShinPivot, _crankAngleRad);
            UpdateArticulatedLeg(_rightThighPivot, _rightShinPivot, _crankAngleRad + math.PI);

            // 3. Bike lateral sway in out-of-saddle climbs/sprints
            if (_bikeBodyPivot != null)
            {
                float swayDeg = math.sin(_crankAngleRad) * (6.5f * _outOfSaddleBlend + 0.8f * (1.0f - _supertuckBlend));
                _bikeBodyPivot.localRotation = Quaternion.Euler(0.0f, 0.0f, swayDeg);
            }

            // 4. Synchronized Hips + Upper Body posture (Seated -> Out-of-Saddle -> Aero Supertuck with ZERO gap!)
            if (_riderHips != null)
            {
                float hipsY = 0.12f * _outOfSaddleBlend - 0.03f * _supertuckBlend;
                float hipsZ = 0.09f * _outOfSaddleBlend + 0.04f * _supertuckBlend;
                _riderHips.localPosition = new Vector3(_seatedHipsLocalPos.x, _seatedHipsLocalPos.y + hipsY, _seatedHipsLocalPos.z + hipsZ);
            }
            if (_riderUpperBody != null)
            {
                float yOffset = 0.12f * _outOfSaddleBlend - 0.05f * _supertuckBlend;
                float zOffset = 0.09f * _outOfSaddleBlend + 0.06f * _supertuckBlend;
                float torsoPitch = math.lerp(34.0f, 24.0f, _outOfSaddleBlend);
                torsoPitch = math.lerp(torsoPitch, 56.0f, _supertuckBlend);
                float shoulderRoll = -math.sin(_crankAngleRad) * (3.5f * _outOfSaddleBlend);

                _riderUpperBody.localPosition = new Vector3(
                    _seatedTorsoLocalPos.x,
                    _seatedTorsoLocalPos.y + yOffset,
                    _seatedTorsoLocalPos.z + zOffset);
                _riderUpperBody.localRotation = Quaternion.Euler(torsoPitch, 0.0f, shoulderRoll);
            }
            else
            {
                // Fallback for simple v1/debug prefabs without articulated rig
                float yScale = isSupertuck ? 0.85f : 1.0f;
                Vector3 scale = _cachedTransform.localScale;
                if (math.abs(scale.y - yScale) > 0.001f)
                {
                    _cachedTransform.localScale = new Vector3(scale.x, yScale, scale.z);
                }
            }

            // 5. Rear safety/brake LED tail light (always subtly visible in peloton, bright on braking/dusk!)
            if (_tailLightObj != null)
            {
                if (!_tailLightObj.activeSelf)
                {
                    _tailLightObj.SetActive(true);
                }
            }
        }

        private void UpdateArticulatedLeg(Transform thighPivot, Transform shinPivot, float phaseRad)
        {
            if (thighPivot == null) return;
            // Pedal circle motion: sin > 0 = forward stroke, cos > 0 = top dead center
            float pedalUp = math.cos(phaseRad);
            float pedalFwd = math.sin(phaseRad);

            // Thigh swings between -18 deg (bottom stroke) and -58 deg (top stroke)
            float thighPitchDeg = -36.0f - pedalUp * 20.0f - pedalFwd * 6.0f + _outOfSaddleBlend * 10.0f;
            thighPivot.localRotation = Quaternion.Euler(thighPitchDeg, 0.0f, 0.0f);

            if (shinPivot != null)
            {
                // Knee bends most at top of pedal stroke (~78 deg) and extends near bottom (~24 deg)
                float kneeBendDeg = 52.0f + pedalUp * 26.0f - pedalFwd * 8.0f - _outOfSaddleBlend * 12.0f;
                shinPivot.localRotation = Quaternion.Euler(kneeBendDeg, 0.0f, 0.0f);
            }
        }
    }
}
