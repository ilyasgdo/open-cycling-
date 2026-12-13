using System;
using Unity.Mathematics;
using UnityEngine;
using Velo.Procedural.Spline;

namespace Velo.Presentation.World
{
    /// <summary>
    /// Brings the cycling race &amp; open roads to life with strictly 0 B GC Alloc per frame:
    /// 1. **Mavic Yellow Neutral Service Car** (estate wagon + roof rack with 2 spare road bikes +
    ///    rotating wheels + headlights/taillights) cruising smoothly ahead of the peloton/rider.
    /// 2. **Tour-de-France TV Camera Motorbike** gliding smoothly alongside the front group on the left shoulder.
    /// 3. **6 Oncoming Civilian Cars** (metallic silver, deep blue, pearl white, slate, crimson, dark green)
    ///    travelling smoothly in the opposite lane (`-halfW * 0.54f`) and seamlessly recycling inside a
    ///    `[-180 m, +420 m]` sliding window around the local cyclist without ever obstructing the rider lane.
    /// Headlights &amp; brake lights automatically brighten during Sunset, Rain, and Starry Night!
    /// </summary>
    public sealed class LivingTrafficAndConvoyController : MonoBehaviour
    {
        private const int OncomingCarCount = 6;

        private Transform _root;
        private Mesh _boxMesh;
        private Mesh _cylMesh;

        private Material _mavicYellowMat;
        private Material _tvMotoMat;
        private Material _glassMat;
        private Material _tireMat;
        private Material _chromeMat;
        private Material _headlightMat;
        private Material _taillightMat;
        private Material[] _civilianBodyMats;

        private Transform _mavicCar;
        private Transform[] _mavicWheels;
        private double _mavicS;

        private Transform _tvMoto;
        private Transform[] _motoWheels;
        private double _motoS;

        private Transform[] _oncomingCars;
        private Transform[][] _oncomingWheels;
        private double[] _oncomingS;
        private float[] _oncomingSpeedMps;
        private float _wheelSpinAngle;

        private bool _initialized;
        private bool _lightsBright;

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            _root = new GameObject("LivingTrafficAndConvoy_Root").transform;
            _root.SetParent(transform, false);

            _boxMesh = CreatePrimitiveMeshCopy(PrimitiveType.Cube);
            _cylMesh = CreatePrimitiveMeshCopy(PrimitiveType.Cylinder);

            Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color") ?? lit;

            _mavicYellowMat = CreateMat(lit, "MavicYellow", new Color(0.98f, 0.80f, 0.06f, 1f), 0.25f, 0.78f);
            _tvMotoMat = CreateMat(lit, "TvMotoNavy", new Color(0.10f, 0.14f, 0.26f, 1f), 0.35f, 0.76f);
            _glassMat = CreateMat(lit, "AutoGlass", new Color(0.14f, 0.20f, 0.28f, 1f), 0.10f, 0.92f);
            _tireMat = CreateMat(lit, "AutoTire", new Color(0.10f, 0.10f, 0.11f, 1f), 0.05f, 0.25f);
            _chromeMat = CreateMat(lit, "AutoChrome", new Color(0.78f, 0.80f, 0.84f, 1f), 0.82f, 0.85f);
            _headlightMat = CreateMat(unlit, "AutoHeadlight", new Color(1.0f, 0.97f, 0.86f, 1f), 0f, 1f);
            _taillightMat = CreateMat(unlit, "AutoTaillight", new Color(0.95f, 0.14f, 0.12f, 1f), 0f, 1f);

            Color[] civilianPalette =
            {
                new Color(0.78f, 0.80f, 0.84f, 1f), // Metallic Silver
                new Color(0.16f, 0.30f, 0.56f, 1f), // French Blue
                new Color(0.90f, 0.91f, 0.93f, 1f), // Pearl White
                new Color(0.24f, 0.26f, 0.30f, 1f), // Graphite Slate
                new Color(0.68f, 0.16f, 0.18f, 1f), // Bordeaux Red
                new Color(0.18f, 0.34f, 0.26f, 1f)  // Racing Green
            };
            _civilianBodyMats = new Material[civilianPalette.Length];
            for (int i = 0; i < civilianPalette.Length; i++)
            {
                _civilianBodyMats[i] = CreateMat(lit, $"CivilianBody_{i}", civilianPalette[i], 0.38f, 0.80f);
            }

            // 1. Mavic Neutral Service Estate Car (with 2 roof bikes!)
            BuildMavicServiceCar();

            // 2. Tour-de-France TV Camera Motorbike
            BuildTvCameraMotorbike();

            // 3. 6 Oncoming Civilian Cars
            _oncomingCars = new Transform[OncomingCarCount];
            _oncomingWheels = new Transform[OncomingCarCount][];
            _oncomingS = new double[OncomingCarCount];
            _oncomingSpeedMps = new float[OncomingCarCount];

            for (int i = 0; i < OncomingCarCount; i++)
            {
                _oncomingCars[i] = BuildCivilianCar(i, _civilianBodyMats[i % _civilianBodyMats.Length], out _oncomingWheels[i]);
                _oncomingS[i] = 95.0 + i * 78.0;
                _oncomingSpeedMps[i] = 11.5f + (i % 3) * 2.8f; // 41..61 km/h oncoming
            }

            _mavicS = 48.0;
            _motoS = 26.0;
        }

        public void ResetForRoute(double startDistanceMeters)
        {
            _mavicS = startDistanceMeters + 46.0;
            _motoS = startDistanceMeters + 24.0;
            if (_oncomingS != null)
            {
                for (int i = 0; i < OncomingCarCount; i++)
                {
                    _oncomingS[i] = startDistanceMeters + 85.0 + i * 78.0;
                }
            }
        }

        public void SetNightOrRainLighting(bool brightLights)
        {
            if (!_initialized || _lightsBright == brightLights) return;
            _lightsBright = brightLights;
            Color headCol = brightLights ? new Color(1.45f, 1.38f, 1.15f, 1f) : new Color(0.95f, 0.93f, 0.84f, 1f);
            Color tailCol = brightLights ? new Color(1.50f, 0.16f, 0.12f, 1f) : new Color(0.85f, 0.12f, 0.10f, 1f);
            SetMatColor(_headlightMat, headCol);
            SetMatColor(_taillightMat, tailCol);
        }

        /// <summary>
        /// Updates race convoy &amp; oncoming traffic along the active RoadSpline3D with strictly 0 B GC Alloc.
        /// </summary>
        public void TickZeroGc(RoadSpline3D spline, double riderDistanceMeters, float riderSpeedMps, float dt)
        {
            if (!_initialized || spline == null || spline.SampleCount < 4) return;

            double trackLen = spline.TrackLengthMeters;
            if (trackLen < 60.0) return;

            _wheelSpinAngle = (_wheelSpinAngle + math.max(riderSpeedMps, 8.0f) * dt * 140.0f) % 360.0f;
            Quaternion wheelSpinRot = Quaternion.Euler(_wheelSpinAngle, 0f, 90f);

            // 1. Mavic Neutral Service Car: paces smoothly 42..58 m ahead of the rider
            double targetMavicS = riderDistanceMeters + 48.0;
            if (targetMavicS >= trackLen - 18.0) targetMavicS = trackLen - 18.0;
            if (Math.Abs(_mavicS - targetMavicS) > 120.0)
                _mavicS = targetMavicS;
            else
                _mavicS += (targetMavicS - _mavicS) * math.clamp(dt * 1.4f, 0.0f, 1.0f);

            PlaceVehicleOnSpline(_mavicCar, _mavicWheels, spline, _mavicS, lateralFactor: 0.38f, facingForward: true, wheelSpinRot);

            // 2. TV Camera Motorbike: weaves gently 18..28 m ahead on the left side of the rider lane
            double motoWave = Math.Sin(Time.time * 0.35) * 4.5;
            double targetMotoS = riderDistanceMeters + 22.0 + motoWave;
            if (targetMotoS >= trackLen - 12.0) targetMotoS = trackLen - 12.0;
            if (Math.Abs(_motoS - targetMotoS) > 90.0)
                _motoS = targetMotoS;
            else
                _motoS += (targetMotoS - _motoS) * math.clamp(dt * 1.8f, 0.0f, 1.0f);

            PlaceVehicleOnSpline(_tvMoto, _motoWheels, spline, _motoS, lateralFactor: -0.22f, facingForward: true, wheelSpinRot);

            // 3. Oncoming Civilian Cars: travel towards the rider in the opposite lane (`lateralFactor = -0.58f`)
            Quaternion oncomingSpinRot = Quaternion.Euler(-_wheelSpinAngle * 1.25f, 0f, 90f);
            for (int i = 0; i < OncomingCarCount; i++)
            {
                _oncomingS[i] -= _oncomingSpeedMps[i] * dt;

                // Keep cars circulating naturally in [-120 m .. +440 m] around the rider
                if (_oncomingS[i] < riderDistanceMeters - 120.0 || _oncomingS[i] < 12.0)
                {
                    double respawn = riderDistanceMeters + 300.0 + (i * 42.0);
                    if (respawn >= trackLen - 20.0)
                    {
                        _oncomingCars[i].gameObject.SetActive(false);
                        continue;
                    }
                    _oncomingS[i] = respawn;
                }
                else if (_oncomingS[i] > riderDistanceMeters + 460.0)
                {
                    _oncomingS[i] = riderDistanceMeters + 260.0 + (i * 34.0);
                }

                if (_oncomingS[i] >= trackLen - 14.0)
                {
                    _oncomingCars[i].gameObject.SetActive(false);
                    continue;
                }

                if (!_oncomingCars[i].gameObject.activeSelf)
                    _oncomingCars[i].gameObject.SetActive(true);

                PlaceVehicleOnSpline(
                    _oncomingCars[i],
                    _oncomingWheels[i],
                    spline,
                    _oncomingS[i],
                    lateralFactor: -0.58f,
                    facingForward: false,
                    oncomingSpinRot);
            }
        }

        private static void PlaceVehicleOnSpline(
            Transform vehicle,
            Transform[] wheels,
            RoadSpline3D spline,
            double distanceS,
            float lateralFactor,
            bool facingForward,
            Quaternion wheelSpinRot)
        {
            if (vehicle == null) return;
            int idx = Mathf.Clamp((int)Math.Round(distanceS / RoadSpline3D.DefaultSampleStepMeters), 0, spline.SampleCount - 1);
            float halfW = math.max(2.8f, spline.Samples[idx].RoadWidthMeters * 0.5f);
            float lat = lateralFactor * halfW;

            spline.EvaluatePose(distanceS, lat, out float3 pos, out float3 fwd, out float3 up);
            Vector3 worldPos = new Vector3(pos.x, pos.y + 0.03f, pos.z);
            Vector3 dir = facingForward
                ? new Vector3(fwd.x, fwd.y, fwd.z)
                : new Vector3(-fwd.x, -fwd.y, -fwd.z);
            if (dir.sqrMagnitude < 1e-5f) dir = Vector3.forward;

            vehicle.position = worldPos;
            vehicle.rotation = Quaternion.LookRotation(dir.normalized, Vector3.up);

            if (wheels != null)
            {
                for (int w = 0; w < wheels.Length; w++)
                {
                    if (wheels[w] != null) wheels[w].localRotation = wheelSpinRot;
                }
            }
        }

        private void BuildMavicServiceCar()
        {
            GameObject car = new GameObject("Mavic_NeutralService_Car");
            car.transform.SetParent(_root, false);
            _mavicCar = car.transform;

            // Estate chassis (lower + upper cabin)
            AddPart(_mavicCar, "BodyLower", _boxMesh, _mavicYellowMat, new Vector3(0f, 0.62f, 0f), new Vector3(1.82f, 0.58f, 4.45f));
            AddPart(_mavicCar, "Cabin", _boxMesh, _mavicYellowMat, new Vector3(0f, 1.15f, -0.22f), new Vector3(1.62f, 0.54f, 2.55f));
            AddPart(_mavicCar, "Windshield", _boxMesh, _glassMat, new Vector3(0f, 1.14f, 1.06f), new Vector3(1.52f, 0.44f, 0.14f), Quaternion.Euler(-24f, 0f, 0f));
            AddPart(_mavicCar, "SideWindows", _boxMesh, _glassMat, new Vector3(0f, 1.15f, -0.22f), new Vector3(1.66f, 0.36f, 2.25f));
            AddPart(_mavicCar, "BumperFront", _boxMesh, _tireMat, new Vector3(0f, 0.36f, 2.22f), new Vector3(1.84f, 0.20f, 0.14f));
            AddPart(_mavicCar, "BumperRear", _boxMesh, _tireMat, new Vector3(0f, 0.36f, -2.22f), new Vector3(1.84f, 0.20f, 0.14f));

            // Headlights & Taillights
            AddPart(_mavicCar, "HL_L", _boxMesh, _headlightMat, new Vector3(-0.66f, 0.66f, 2.24f), new Vector3(0.32f, 0.14f, 0.06f));
            AddPart(_mavicCar, "HL_R", _boxMesh, _headlightMat, new Vector3(0.66f, 0.66f, 2.24f), new Vector3(0.32f, 0.14f, 0.06f));
            AddPart(_mavicCar, "TL_L", _boxMesh, _taillightMat, new Vector3(-0.68f, 0.68f, -2.24f), new Vector3(0.34f, 0.14f, 0.06f));
            AddPart(_mavicCar, "TL_R", _boxMesh, _taillightMat, new Vector3(0.68f, 0.68f, -2.24f), new Vector3(0.34f, 0.14f, 0.06f));

            // Roof rack + 2 spare yellow Mavic road bikes on top!
            AddPart(_mavicCar, "RackBarF", _boxMesh, _chromeMat, new Vector3(0f, 1.46f, 0.55f), new Vector3(1.56f, 0.05f, 0.08f));
            AddPart(_mavicCar, "RackBarR", _boxMesh, _chromeMat, new Vector3(0f, 1.46f, -0.75f), new Vector3(1.56f, 0.05f, 0.08f));
            for (int b = -1; b <= 1; b += 2)
            {
                float bx = b * 0.42f;
                AddPart(_mavicCar, $"RoofBikeFrame_{b}", _boxMesh, _mavicYellowMat, new Vector3(bx, 1.88f, -0.10f), new Vector3(0.06f, 0.44f, 0.92f));
                AddPart(_mavicCar, $"RoofBikeWheelF_{b}", _cylMesh, _tireMat, new Vector3(bx, 1.78f, 0.46f), new Vector3(0.56f, 0.03f, 0.56f), Quaternion.Euler(0f, 0f, 90f));
                AddPart(_mavicCar, $"RoofBikeWheelR_{b}", _cylMesh, _tireMat, new Vector3(bx, 1.78f, -0.66f), new Vector3(0.56f, 0.03f, 0.56f), Quaternion.Euler(0f, 0f, 90f));
            }

            _mavicWheels = AddFourWheels(_mavicCar, halfTrack: 0.88f, frontZ: 1.38f, rearZ: -1.35f, radius: 0.34f);
        }

        private void BuildTvCameraMotorbike()
        {
            GameObject moto = new GameObject("TourDeFrance_TV_Motorbike");
            moto.transform.SetParent(_root, false);
            _tvMoto = moto.transform;

            AddPart(_tvMoto, "Fairing", _boxMesh, _tvMotoMat, new Vector3(0f, 0.72f, 0.12f), new Vector3(0.56f, 0.54f, 1.65f));
            AddPart(_tvMoto, "Windscreen", _boxMesh, _glassMat, new Vector3(0f, 1.15f, 0.76f), new Vector3(0.46f, 0.38f, 0.08f), Quaternion.Euler(-30f, 0f, 0f));
            AddPart(_tvMoto, "PilotTorso", _boxMesh, _mavicYellowMat, new Vector3(0f, 1.24f, 0.18f), new Vector3(0.44f, 0.58f, 0.32f));
            AddPart(_tvMoto, "PilotHelmet", _boxMesh, _chromeMat, new Vector3(0f, 1.64f, 0.22f), new Vector3(0.28f, 0.28f, 0.30f));
            // Rear cameraman facing backward with broadcast TV camera!
            AddPart(_tvMoto, "CamOperator", _boxMesh, _tireMat, new Vector3(0f, 1.26f, -0.34f), new Vector3(0.42f, 0.56f, 0.30f));
            AddPart(_tvMoto, "CamHelmet", _boxMesh, _mavicYellowMat, new Vector3(0f, 1.64f, -0.34f), new Vector3(0.28f, 0.26f, 0.28f));
            AddPart(_tvMoto, "TvCamera", _boxMesh, _chromeMat, new Vector3(0.20f, 1.46f, -0.58f), new Vector3(0.16f, 0.20f, 0.52f));
            AddPart(_tvMoto, "Headlight", _boxMesh, _headlightMat, new Vector3(0f, 0.84f, 0.96f), new Vector3(0.26f, 0.16f, 0.06f));
            AddPart(_tvMoto, "Taillight", _boxMesh, _taillightMat, new Vector3(0f, 0.82f, -0.86f), new Vector3(0.24f, 0.12f, 0.06f));

            _motoWheels = new Transform[2];
            _motoWheels[0] = AddPart(_tvMoto, "WheelF", _cylMesh, _tireMat, new Vector3(0f, 0.34f, 0.76f), new Vector3(0.68f, 0.08f, 0.68f), Quaternion.Euler(0f, 0f, 90f));
            _motoWheels[1] = AddPart(_tvMoto, "WheelR", _cylMesh, _tireMat, new Vector3(0f, 0.34f, -0.74f), new Vector3(0.68f, 0.10f, 0.68f), Quaternion.Euler(0f, 0f, 90f));
        }

        private Transform BuildCivilianCar(int index, Material bodyMat, out Transform[] wheels)
        {
            GameObject car = new GameObject($"Oncoming_CivilianCar_{index}");
            car.transform.SetParent(_root, false);
            Transform t = car.transform;

            AddPart(t, "BodyLower", _boxMesh, bodyMat, new Vector3(0f, 0.58f, 0f), new Vector3(1.78f, 0.54f, 4.18f));
            AddPart(t, "Cabin", _boxMesh, bodyMat, new Vector3(0f, 1.08f, -0.15f), new Vector3(1.56f, 0.50f, 2.05f));
            AddPart(t, "Glass", _boxMesh, _glassMat, new Vector3(0f, 1.08f, -0.15f), new Vector3(1.60f, 0.34f, 1.88f));
            AddPart(t, "Windshield", _boxMesh, _glassMat, new Vector3(0f, 1.08f, 0.86f), new Vector3(1.48f, 0.42f, 0.12f), Quaternion.Euler(-28f, 0f, 0f));
            AddPart(t, "HL_L", _boxMesh, _headlightMat, new Vector3(-0.62f, 0.62f, 2.11f), new Vector3(0.30f, 0.14f, 0.05f));
            AddPart(t, "HL_R", _boxMesh, _headlightMat, new Vector3(0.62f, 0.62f, 2.11f), new Vector3(0.30f, 0.14f, 0.05f));
            AddPart(t, "TL_L", _boxMesh, _taillightMat, new Vector3(-0.64f, 0.64f, -2.11f), new Vector3(0.32f, 0.12f, 0.05f));
            AddPart(t, "TL_R", _boxMesh, _taillightMat, new Vector3(0.64f, 0.64f, -2.11f), new Vector3(0.32f, 0.12f, 0.05f));

            wheels = AddFourWheels(t, halfTrack: 0.86f, frontZ: 1.28f, rearZ: -1.26f, radius: 0.33f);
            return t;
        }

        private Transform[] AddFourWheels(Transform parent, float halfTrack, float frontZ, float rearZ, float radius)
        {
            Transform[] arr = new Transform[4];
            float d = radius * 2f;
            Quaternion q = Quaternion.Euler(0f, 0f, 90f);
            arr[0] = AddPart(parent, "W_FL", _cylMesh, _tireMat, new Vector3(-halfTrack, radius, frontZ), new Vector3(d, 0.11f, d), q);
            arr[1] = AddPart(parent, "W_FR", _cylMesh, _tireMat, new Vector3(halfTrack, radius, frontZ), new Vector3(d, 0.11f, d), q);
            arr[2] = AddPart(parent, "W_RL", _cylMesh, _tireMat, new Vector3(-halfTrack, radius, rearZ), new Vector3(d, 0.11f, d), q);
            arr[3] = AddPart(parent, "W_RR", _cylMesh, _tireMat, new Vector3(halfTrack, radius, rearZ), new Vector3(d, 0.11f, d), q);
            return arr;
        }

        private static Transform AddPart(Transform parent, string name, Mesh mesh, Material mat, Vector3 localPos, Vector3 localScale, Quaternion? localRot = null)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot ?? Quaternion.identity;
            go.transform.localScale = localScale;
            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            return go.transform;
        }

        private static Material CreateMat(Shader shader, string name, Color col, float metallic, float smoothness)
        {
            Material m = new Material(shader) { name = $"Velo_Convoy_{name}" };
            SetMatColor(m, col);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smoothness);
            return m;
        }

        private static void SetMatColor(Material m, Color col)
        {
            if (m == null) return;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", col);
            if (m.HasProperty("_Color")) m.SetColor("_Color", col);
        }

        private static Mesh CreatePrimitiveMeshCopy(PrimitiveType type)
        {
            GameObject tmp = GameObject.CreatePrimitive(type);
            Mesh copy = Instantiate(tmp.GetComponent<MeshFilter>().sharedMesh);
            Destroy(tmp);
            return copy;
        }

        private void OnDestroy()
        {
            if (_boxMesh != null) Destroy(_boxMesh);
            if (_cylMesh != null) Destroy(_cylMesh);
            if (_mavicYellowMat != null) Destroy(_mavicYellowMat);
            if (_tvMotoMat != null) Destroy(_tvMotoMat);
            if (_glassMat != null) Destroy(_glassMat);
            if (_tireMat != null) Destroy(_tireMat);
            if (_chromeMat != null) Destroy(_chromeMat);
            if (_headlightMat != null) Destroy(_headlightMat);
            if (_taillightMat != null) Destroy(_taillightMat);
            if (_civilianBodyMats != null)
            {
                for (int i = 0; i < _civilianBodyMats.Length; i++)
                    if (_civilianBodyMats[i] != null) Destroy(_civilianBodyMats[i]);
            }
        }
    }
}
