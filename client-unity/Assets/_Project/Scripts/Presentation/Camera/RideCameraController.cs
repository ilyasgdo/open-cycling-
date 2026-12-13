using Unity.Mathematics;
using UnityEngine;

namespace Velo.Presentation.CameraRig
{
    public enum RideCameraMode : byte
    {
        FollowThirdPerson = 0,
        PelotonClose = 1,
        FirstPersonCockpit = 2,
        SideBroadcast = 3,
        HelicopterDrone = 4,
        RearViewMirror = 5
    }

    /// <summary>
    /// 6-mode Pro Cycling Camera Rig (Zero-GC per frame):
    /// 1. 3e personne dynamique (défaut)
    /// 2. 3e personne proche peloton
    /// 3. Vue Première Personne (Guidon / Cockpit)
    /// 4. Vue latérale moto-TV
    /// 5. Vue hélicoptère / drone
    /// 6. Rétroviseur / vue arrière peloton
    /// </summary>
    public sealed class RideCameraController
    {
        private RideCameraMode _mode = RideCameraMode.FollowThirdPerson;
        private bool _hasSnapped;
        private float _smoothedGrade;
        private Vector3 _smoothedLookTarget;
        private bool _hasLookTarget;

        public RideCameraMode Mode => _mode;

        public string CurrentModeLabel
        {
            get
            {
                switch (_mode)
                {
                    case RideCameraMode.FollowThirdPerson: return "CAM 1 · 3e Pers.";
                    case RideCameraMode.PelotonClose: return "CAM 2 · Peloton";
                    case RideCameraMode.FirstPersonCockpit: return "CAM 3 · Guidon";
                    case RideCameraMode.SideBroadcast: return "CAM 4 · Moto TV";
                    case RideCameraMode.HelicopterDrone: return "CAM 5 · Drone";
                    case RideCameraMode.RearViewMirror: return "CAM 6 · Rétro";
                    default: return "CAM 1";
                }
            }
        }

        public void CycleMode()
        {
            _mode = (RideCameraMode)(((int)_mode + 1) % 6);
            _hasSnapped = false;
            _hasLookTarget = false;
        }

        public void SetMode(RideCameraMode mode)
        {
            _mode = mode;
            _hasSnapped = false;
            _hasLookTarget = false;
        }

        public void UpdateCamera(Camera cam, in float3 pos, in float3 fwd, in float3 up, float speedMps, float dt)
        {
            float3 fallbackAhead = pos + fwd * 24.0f;
            float horiz = math.max(0.001f, math.length(new float2(fwd.x, fwd.z)));
            float inferredGrade = math.clamp(fwd.y / horiz, -0.25f, 0.25f);
            UpdateCamera(cam, in pos, in fwd, in up, speedMps, dt, inferredGrade, in fallbackAhead);
        }

        /// <summary>
        /// Slope-aware pro cycling camera (Zero-GC per frame):
        /// Keeps the camera horizon anchored to true world gravity (Vector3.up) instead of pitching 1:1
        /// with the road, dynamically lowers camera height on climbs so the road rises dramatically
        /// ahead in 3D perspective, and elevates slightly on descents to open the valley view.
        /// </summary>
        public void UpdateCamera(
            Camera cam,
            in float3 pos,
            in float3 fwd,
            in float3 up,
            float speedMps,
            float dt,
            float gradeFraction,
            in float3 roadLookaheadPos)
        {
            if (cam == null) return;

            Vector3 riderPos = new Vector3(pos.x, pos.y, pos.z);
            Vector3 forward = new Vector3(fwd.x, fwd.y, fwd.z);
            if (forward.sqrMagnitude < 1e-6f) forward = Vector3.forward;
            forward.Normalize();

            // True world-horizontal basis (gravity-locked horizon so climbs visibly rise in 3D!)
            Vector3 flatFwd = new Vector3(forward.x, 0.0f, forward.z);
            if (flatFwd.sqrMagnitude < 1e-5f) flatFwd = Vector3.forward;
            flatFwd.Normalize();
            Vector3 flatRight = Vector3.Cross(Vector3.up, flatFwd).normalized;

            float clampedGrade = math.clamp(gradeFraction, -0.22f, 0.25f);
            _smoothedGrade = !_hasSnapped
                ? clampedGrade
                : Mathf.Lerp(_smoothedGrade, clampedGrade, math.saturate(dt * 3.5f));

            // Real 3D lookahead elevation delta along the road ~24-28 m ahead
            Vector3 aheadPos = new Vector3(roadLookaheadPos.x, roadLookaheadPos.y, roadLookaheadPos.z);
            float aheadRiseY = aheadPos.y - riderPos.y;

            Vector3 desiredPos;
            Vector3 lookTarget;
            float targetFov = 62.0f;
            float smoothRate = 8.0f;
            float climbAmount = math.clamp(_smoothedGrade, 0.0f, 0.20f);     // 0 .. 0.20
            float descentAmount = math.clamp(-_smoothedGrade, 0.0f, 0.18f);  // 0 .. 0.18

            switch (_mode)
            {
                case RideCameraMode.PelotonClose:
                {
                    // Low, intimate climbing angle: drops slightly on steep ramps while keeping gaze near-level
                    float camHeight = 1.92f - climbAmount * 4.2f + descentAmount * 3.5f;
                    float camBack = 4.25f - climbAmount * 3.5f;
                    desiredPos = riderPos - flatFwd * camBack + Vector3.up * camHeight + flatRight * 0.45f;
                    // Keep gaze largely horizon-anchored so the road ahead visibly climbs into the upper frame!
                    float lookY = riderPos.y + 1.18f + aheadRiseY * 0.16f - descentAmount * 1.2f;
                    lookTarget = riderPos + flatFwd * 15.0f;
                    lookTarget.y = lookY;
                    targetFov = 63.0f - climbAmount * 24.0f + descentAmount * 24.0f;
                    smoothRate = 10.0f;
                    break;
                }

                case RideCameraMode.FirstPersonCockpit:
                {
                    // Eye level above handlebars: horizon tracks only ~35% of road slope so the climb looms ahead
                    desiredPos = riderPos + forward * 0.42f + Vector3.up * 1.52f;
                    float lookY = riderPos.y + 1.30f + aheadRiseY * 0.35f;
                    lookTarget = riderPos + flatFwd * 24.0f;
                    lookTarget.y = lookY;
                    targetFov = 68.0f + descentAmount * 26.0f;
                    smoothRate = 28.0f;
                    break;
                }

                case RideCameraMode.SideBroadcast:
                {
                    // True level TV moto camera: side profile exposes the exact geometric climbing angle!
                    desiredPos = riderPos + flatRight * 5.6f + flatFwd * 1.8f + Vector3.up * 1.65f;
                    lookTarget = riderPos + flatFwd * 1.2f + Vector3.up * (1.15f + _smoothedGrade * 2.2f);
                    targetFov = 54.0f;
                    smoothRate = 7.0f;
                    break;
                }

                case RideCameraMode.HelicopterDrone:
                {
                    desiredPos = riderPos - flatFwd * 14.5f + flatRight * 10.0f + Vector3.up * 16.5f;
                    lookTarget = riderPos + flatFwd * 11.0f + Vector3.up * (1.0f + aheadRiseY * 0.45f);
                    targetFov = 52.0f;
                    smoothRate = 4.5f;
                    break;
                }

                case RideCameraMode.RearViewMirror:
                {
                    desiredPos = riderPos + flatFwd * 4.0f + Vector3.up * 1.95f;
                    lookTarget = riderPos - flatFwd * 14.0f + Vector3.up * (1.15f - _smoothedGrade * 5.0f);
                    targetFov = 64.0f;
                    smoothRate = 10.0f;
                    break;
                }

                case RideCameraMode.FollowThirdPerson:
                default:
                {
                    // Pro cycling broadcast follow camera:
                    // - On climbs: camera drops lower behind rear wheel & pulls slightly closer while horizon stays level,
                    //   making the road climb visibly upward into the upper third of the frame!
                    // - On descents: camera rises slightly & widens FOV to open up the valley plunge!
                    float speedFovBoost = math.clamp((speedMps - 8.0f) * 0.55f, 0.0f, 7.5f);
                    float camHeight = 2.68f - climbAmount * 6.2f + descentAmount * 4.2f;
                    camHeight = math.clamp(camHeight, 1.55f, 3.55f);
                    float camBack = 6.75f - climbAmount * 6.5f + descentAmount * 3.0f;
                    camBack = math.clamp(camBack, 5.2f, 7.6f);

                    // Keep camera safely above the road surface behind the rider on convex crests
                    float rearRoadApproxY = riderPos.y - _smoothedGrade * camBack;
                    float minSafeCamY = rearRoadApproxY + 1.35f;
                    float desiredY = math.max(riderPos.y + camHeight - climbAmount * 1.2f, minSafeCamY);

                    desiredPos = riderPos - flatFwd * camBack;
                    desiredPos.y = desiredY;

                    // Target stays anchored close to true horizon so rising climbs project visibly upward into the upper third of the screen!
                    Vector3 flatAhead = riderPos + flatFwd * 16.0f;
                    float targetY = riderPos.y + 1.18f + aheadRiseY * 0.14f - descentAmount * 1.2f;
                    lookTarget = new Vector3(flatAhead.x, targetY, flatAhead.z);

                    targetFov = 59.0f + speedFovBoost - climbAmount * 24.0f + descentAmount * 28.0f;
                    targetFov = math.clamp(targetFov, 54.0f, 72.0f);
                    smoothRate = 8.0f;
                    break;
                }
            }

            Transform camT = cam.transform;
            if (!_hasSnapped || camT.position.sqrMagnitude < 0.01f)
            {
                camT.position = desiredPos;
                _smoothedLookTarget = lookTarget;
                _hasSnapped = true;
                _hasLookTarget = true;
            }
            else
            {
                float posLerp = math.saturate(dt * smoothRate);
                float lookLerp = math.saturate(dt * (smoothRate + 3.0f));
                camT.position = Vector3.Lerp(camT.position, desiredPos, posLerp);
                _smoothedLookTarget = _hasLookTarget
                    ? Vector3.Lerp(_smoothedLookTarget, lookTarget, lookLerp)
                    : lookTarget;
                _hasLookTarget = true;
            }

            // Always use true gravity Vector3.up so the sky/horizon never tilts with the slope!
            camT.LookAt(_smoothedLookTarget, Vector3.up);
            cam.fieldOfView = Mathf.Lerp(cam.fieldOfView, targetFov, math.saturate(dt * 5.0f));
        }
    }
}
