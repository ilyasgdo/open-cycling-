using Unity.Mathematics;
using UnityEngine;

namespace Velo.Presentation.World
{
    public enum WeatherPreset : byte
    {
        AlpineSun = 0,
        MorningMist = 1,
        GoldenSunset = 2,
        AlpineRain = 3,
        StarryNight = 4
    }

    /// <summary>
    /// Sprint D Dynamic Weather &amp; Day/Night Atmosphere Controller (Zero-GC per frame):
    /// - 5 instant presets: Alpine Sun, Morning Mist, Golden Sunset, Alpine Rain (1-draw-call instanced streaks), Starry Night
    /// - Controls sun elevation/color, trilight ambient, skybox exposure, exponential fog,
    ///   bike front headlight (at night/rain), and lightweight rain streaks following the local rider.
    /// </summary>
    public sealed class DynamicWeatherAndSkyController : MonoBehaviour
    {
        private const int RainDropCount = 160;

        private Light _sunLight;
        private Light _bikeHeadlight;
        private Transform _headlightTransform;
        private Mesh _rainStreakMesh;
        private Material _rainStreakMat;
        private Matrix4x4[] _rainMatrices;
        private float3[] _rainOffsets;
        private float _rainFallPhase;
        private WeatherPreset _preset = WeatherPreset.AlpineSun;

        public WeatherPreset CurrentPreset => _preset;

        public string CurrentWeatherLabel
        {
            get
            {
                switch (_preset)
                {
                    case WeatherPreset.AlpineSun: return "MÉTÉO · Soleil";
                    case WeatherPreset.MorningMist: return "MÉTÉO · Brume";
                    case WeatherPreset.GoldenSunset: return "MÉTÉO · Coucher";
                    case WeatherPreset.AlpineRain: return "MÉTÉO · Pluie";
                    case WeatherPreset.StarryNight: return "MÉTÉO · Nuit";
                    default: return "MÉTÉO";
                }
            }
        }

        public void Initialize(Light sunLight)
        {
            _sunLight = sunLight;
            CreateBikeHeadlight();
            if (!Application.isBatchMode)
            {
                InitializeRainStreaks();
            }
            ApplyPreset(_preset);
        }

        public void CycleWeather()
        {
            _preset = (WeatherPreset)(((int)_preset + 1) % 5);
            ApplyPreset(_preset);
        }

        public void ApplyPreset(WeatherPreset preset)
        {
            _preset = preset;
            bool isNight = preset == WeatherPreset.StarryNight;
            bool isRain = preset == WeatherPreset.AlpineRain;

            Color sunCol;
            float sunInt;
            Vector3 sunRot;
            Color skyAmb, eqAmb, gndAmb, fogCol;
            float fogDensity;
            float skyExposure;

            switch (preset)
            {
                case WeatherPreset.MorningMist:
                    sunCol = new Color(1.0f, 0.86f, 0.72f, 1f);
                    sunInt = 1.15f;
                    sunRot = new Vector3(16f, 52f, 0f);
                    skyAmb = new Color(0.68f, 0.76f, 0.86f, 1f);
                    eqAmb = new Color(0.70f, 0.72f, 0.74f, 1f);
                    gndAmb = new Color(0.30f, 0.34f, 0.30f, 1f);
                    fogCol = new Color(0.78f, 0.82f, 0.86f, 1f);
                    fogDensity = 0.0028f;
                    skyExposure = 0.92f;
                    break;

                case WeatherPreset.GoldenSunset:
                    sunCol = new Color(1.0f, 0.62f, 0.32f, 1f);
                    sunInt = 1.45f;
                    sunRot = new Vector3(11f, -68f, 0f);
                    skyAmb = new Color(0.48f, 0.44f, 0.62f, 1f);
                    eqAmb = new Color(0.72f, 0.46f, 0.32f, 1f);
                    gndAmb = new Color(0.22f, 0.18f, 0.16f, 1f);
                    fogCol = new Color(0.84f, 0.56f, 0.38f, 1f);
                    fogDensity = 0.0014f;
                    skyExposure = 0.82f;
                    break;

                case WeatherPreset.AlpineRain:
                    sunCol = new Color(0.74f, 0.80f, 0.88f, 1f);
                    sunInt = 0.78f;
                    sunRot = new Vector3(48f, -20f, 0f);
                    skyAmb = new Color(0.42f, 0.48f, 0.56f, 1f);
                    eqAmb = new Color(0.38f, 0.42f, 0.48f, 1f);
                    gndAmb = new Color(0.18f, 0.20f, 0.22f, 1f);
                    fogCol = new Color(0.52f, 0.58f, 0.65f, 1f);
                    fogDensity = 0.0024f;
                    skyExposure = 0.58f;
                    break;

                case WeatherPreset.StarryNight:
                    sunCol = new Color(0.42f, 0.56f, 0.86f, 1f);
                    sunInt = 0.26f;
                    sunRot = new Vector3(38f, 120f, 0f);
                    skyAmb = new Color(0.08f, 0.11f, 0.20f, 1f);
                    eqAmb = new Color(0.07f, 0.09f, 0.15f, 1f);
                    gndAmb = new Color(0.04f, 0.05f, 0.07f, 1f);
                    fogCol = new Color(0.06f, 0.08f, 0.14f, 1f);
                    fogDensity = 0.0016f;
                    skyExposure = 0.18f;
                    break;

                case WeatherPreset.AlpineSun:
                default:
                    sunCol = new Color(1.0f, 0.94f, 0.84f, 1f);
                    sunInt = 1.60f;
                    sunRot = new Vector3(34f, -32f, 0f);
                    skyAmb = new Color(0.56f, 0.72f, 0.92f, 1f);
                    eqAmb = new Color(0.54f, 0.60f, 0.66f, 1f);
                    gndAmb = new Color(0.24f, 0.28f, 0.22f, 1f);
                    fogCol = new Color(0.72f, 0.82f, 0.92f, 1f);
                    fogDensity = 0.00075f;
                    skyExposure = 1.05f;
                    break;
            }

            if (_sunLight != null)
            {
                _sunLight.color = sunCol;
                _sunLight.intensity = sunInt;
                _sunLight.transform.rotation = Quaternion.Euler(sunRot);
            }

            RenderSettings.ambientSkyColor = skyAmb;
            RenderSettings.ambientEquatorColor = eqAmb;
            RenderSettings.ambientGroundColor = gndAmb;
            RenderSettings.ambientIntensity = isNight ? 0.35f : 1.0f;
            RenderSettings.fog = true;
            RenderSettings.fogColor = fogCol;
            RenderSettings.fogDensity = fogDensity;

            if (RenderSettings.skybox != null && RenderSettings.skybox.HasProperty("_Exposure"))
            {
                RenderSettings.skybox.SetFloat("_Exposure", skyExposure);
            }

            if (_bikeHeadlight != null)
            {
                _bikeHeadlight.enabled = isNight || isRain;
                _bikeHeadlight.intensity = isNight ? 8.5f : 2.5f;
            }

            // Drive global AAA URP shader uniforms:
            // - _VeloRoadWetness -> mirror rain puddles & specular glare on VeloPbrRoad.shader
            // - _VeloNightGlow -> warm illuminated Parisian windows & storefronts on VeloArchitecturalFacade.shader
            float roadWetness = isRain ? 0.92f : (preset == WeatherPreset.MorningMist ? 0.25f : 0.0f);
            float nightGlow = isNight ? 1.45f : (preset == WeatherPreset.GoldenSunset ? 0.58f : (isRain ? 0.35f : 0.0f));
            Shader.SetGlobalFloat("_VeloRoadWetness", roadWetness);
            Shader.SetGlobalFloat("_VeloNightGlow", nightGlow);
        }

        /// <summary>
        /// Updates bike headlight and renders GPU-instanced falling rain streaks around local rider (0 B GC Alloc).
        /// </summary>
        public void UpdateAroundRider(in float3 pos, in float3 fwd, in float3 up)
        {
            if (_headlightTransform != null && _bikeHeadlight != null && _bikeHeadlight.enabled)
            {
                Vector3 p = new Vector3(pos.x, pos.y + 0.95f, pos.z);
                Vector3 f = new Vector3(fwd.x, fwd.y, fwd.z);
                if (f.sqrMagnitude > 1e-5f)
                {
                    _headlightTransform.position = p + f.normalized * 0.55f;
                    _headlightTransform.rotation = Quaternion.LookRotation(f.normalized + Vector3.down * 0.14f, Vector3.up);
                }
            }

            if (_preset == WeatherPreset.AlpineRain && _rainStreakMesh != null && _rainStreakMat != null && _rainMatrices != null)
            {
                _rainFallPhase = (_rainFallPhase + Time.deltaTime * 22.0f) % 16.0f;
                Vector3 streakScale = new Vector3(0.025f, 0.72f, 0.025f);
                Quaternion tilt = Quaternion.Euler(6.0f, 0.0f, 0.0f);

                for (int i = 0; i < RainDropCount; i++)
                {
                    float3 o = _rainOffsets[i];
                    float y = (o.y - _rainFallPhase) % 16.0f;
                    if (y < 0.0f) y += 16.0f;
                    Vector3 wp = new Vector3(pos.x + o.x, pos.y + y, pos.z + o.z);
                    _rainMatrices[i] = Matrix4x4.TRS(wp, tilt, streakScale);
                }

                RenderParams rp = new RenderParams(_rainStreakMat)
                {
                    shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
                    receiveShadows = false
                };
                Graphics.RenderMeshInstanced(rp, _rainStreakMesh, 0, _rainMatrices, RainDropCount);
            }
        }

        private void CreateBikeHeadlight()
        {
            GameObject go = new GameObject("Bike_Headlight");
            go.transform.SetParent(transform, false);
            _headlightTransform = go.transform;
            _bikeHeadlight = go.AddComponent<Light>();
            _bikeHeadlight.type = LightType.Spot;
            _bikeHeadlight.color = new Color(1.0f, 0.96f, 0.85f, 1f);
            _bikeHeadlight.range = 42.0f;
            _bikeHeadlight.spotAngle = 48.0f;
            _bikeHeadlight.intensity = 8.0f;
            _bikeHeadlight.enabled = false;
        }

        private void InitializeRainStreaks()
        {
            GameObject tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _rainStreakMesh = Instantiate(tmp.GetComponent<MeshFilter>().sharedMesh);
            Destroy(tmp);

            Shader s = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            if (s != null)
            {
                _rainStreakMat = new Material(s) { enableInstancing = true };
                Color col = new Color(0.76f, 0.86f, 0.96f, 0.55f);
                if (_rainStreakMat.HasProperty("_BaseColor")) _rainStreakMat.SetColor("_BaseColor", col);
                if (_rainStreakMat.HasProperty("_Color")) _rainStreakMat.SetColor("_Color", col);
            }

            _rainMatrices = new Matrix4x4[RainDropCount];
            _rainOffsets = new float3[RainDropCount];
            Unity.Mathematics.Random rng = new Unity.Mathematics.Random(0x5A17u);
            for (int i = 0; i < RainDropCount; i++)
            {
                _rainOffsets[i] = new float3(rng.NextFloat(-14f, 14f), rng.NextFloat(0f, 16f), rng.NextFloat(-10f, 22f));
            }
        }

        private void OnDestroy()
        {
            if (_rainStreakMesh != null) Destroy(_rainStreakMesh);
            if (_rainStreakMat != null) Destroy(_rainStreakMat);
        }
    }
}
