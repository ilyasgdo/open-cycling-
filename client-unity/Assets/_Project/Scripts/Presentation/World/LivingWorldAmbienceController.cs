using UnityEngine;

namespace Velo.Presentation.World
{
    /// <summary>
    /// Adds lightweight living-world ambience around the rider with strictly 0 B GC Alloc per frame:
    /// - Soaring animated sky birds circling smoothly in thermals 28-72 m above the route
    /// - Aerodynamic speed / drafting wind streaks streaming past the bike above 36 km/h or inside a peloton slipstream
    /// Works identically in both Procedural and Cesium Google 3D Hybrid modes!
    /// </summary>
    public sealed class LivingWorldAmbienceController : MonoBehaviour
    {
        private const int BirdCount = 14;
        private const int StreakCount = 10;

        private Transform _root;
        private Transform[] _birdRoots;
        private Transform[] _birdLeftWings;
        private Transform[] _birdRightWings;
        private float[] _birdRadii;
        private float[] _birdHeights;
        private float[] _birdSpeeds;
        private float[] _birdPhases;
        private float[] _birdFlapRates;

        private Transform[] _streaks;
        private float[] _streakLateral;
        private float[] _streakHeight;
        private float[] _streakProgress;
        private float[] _streakSpeedMult;

        private Material _birdMat;
        private Material _streakMat;
        private Mesh _quadMesh;
        private bool _initialized;

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            _root = new GameObject("LivingWorldAmbience_Root").transform;
            _root.SetParent(transform, false);

            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
            _birdMat = new Material(unlit) { name = "Velo_SkyBird_Mat" };
            if (_birdMat.HasProperty("_BaseColor")) _birdMat.SetColor("_BaseColor", new Color(0.14f, 0.16f, 0.20f, 1f));
            if (_birdMat.HasProperty("_Color")) _birdMat.SetColor("_Color", new Color(0.14f, 0.16f, 0.20f, 1f));

            _streakMat = new Material(unlit) { name = "Velo_WindStreak_Mat" };
            if (_streakMat.HasProperty("_BaseColor")) _streakMat.SetColor("_BaseColor", new Color(0.92f, 0.96f, 1.0f, 0.45f));
            if (_streakMat.HasProperty("_Color")) _streakMat.SetColor("_Color", new Color(0.92f, 0.96f, 1.0f, 0.45f));
            if (_streakMat.HasProperty("_Surface")) _streakMat.SetFloat("_Surface", 1f);
            _streakMat.renderQueue = 3000;

            _quadMesh = BuildSimpleBoxMesh();

            // 1. Build 14 soaring animated birds
            _birdRoots = new Transform[BirdCount];
            _birdLeftWings = new Transform[BirdCount];
            _birdRightWings = new Transform[BirdCount];
            _birdRadii = new float[BirdCount];
            _birdHeights = new float[BirdCount];
            _birdSpeeds = new float[BirdCount];
            _birdPhases = new float[BirdCount];
            _birdFlapRates = new float[BirdCount];

            for (int i = 0; i < BirdCount; i++)
            {
                GameObject bird = new GameObject($"SkyBird_{i}");
                bird.transform.SetParent(_root, false);
                _birdRoots[i] = bird.transform;

                Transform lw = CreatePart(bird.transform, "LW", new Vector3(-0.34f, 0f, 0f), new Vector3(0.68f, 0.03f, 0.22f), _birdMat);
                Transform rw = CreatePart(bird.transform, "RW", new Vector3(0.34f, 0f, 0f), new Vector3(0.68f, 0.03f, 0.22f), _birdMat);
                _birdLeftWings[i] = lw;
                _birdRightWings[i] = rw;

                float f = (i + 1f) / BirdCount;
                _birdRadii[i] = 28f + (i % 5) * 16f;
                _birdHeights[i] = 26f + (i % 4) * 14f;
                _birdSpeeds[i] = (0.14f + (i % 3) * 0.06f) * ((i & 1) == 0 ? 1f : -1f);
                _birdPhases[i] = f * Mathf.PI * 2f;
                _birdFlapRates[i] = 4.2f + (i % 4) * 1.1f;
            }

            // 2. Build 10 aerodynamic speed/drafting wind streaks
            _streaks = new Transform[StreakCount];
            _streakLateral = new float[StreakCount];
            _streakHeight = new float[StreakCount];
            _streakProgress = new float[StreakCount];
            _streakSpeedMult = new float[StreakCount];

            for (int i = 0; i < StreakCount; i++)
            {
                Transform s = CreatePart(_root, $"WindStreak_{i}", Vector3.zero, new Vector3(0.018f, 0.018f, 2.2f), _streakMat);
                s.gameObject.SetActive(false);
                _streaks[i] = s;
                float side = (i & 1) == 0 ? -1f : 1f;
                _streakLateral[i] = side * (0.75f + (i % 5) * 0.48f);
                _streakHeight[i] = 0.55f + (i % 4) * 0.42f;
                _streakProgress[i] = (float)i / StreakCount;
                _streakSpeedMult[i] = 0.85f + (i % 3) * 0.22f;
            }
        }

        public void TickZeroGc(Vector3 riderPos, Vector3 riderForward, Vector3 riderRight, float speedKmh, float draftSavingPct, float dt)
        {
            if (!_initialized) return;

            float time = Time.time;

            // 1. Animate soaring sky birds smoothly above rider's surroundings (0 B GC)
            for (int i = 0; i < BirdCount; i++)
            {
                float angle = _birdPhases[i] + time * _birdSpeeds[i];
                float r = _birdRadii[i];
                float bx = riderPos.x + Mathf.Cos(angle) * r;
                float bz = riderPos.z + Mathf.Sin(angle) * r;
                float by = riderPos.y + _birdHeights[i] + Mathf.Sin(time * 0.7f + i) * 2.2f;

                float dirSign = _birdSpeeds[i] >= 0f ? 1f : -1f;
                Vector3 tangent = new Vector3(-Mathf.Sin(angle) * dirSign, 0f, Mathf.Cos(angle) * dirSign);
                _birdRoots[i].position = new Vector3(bx, by, bz);
                if (tangent.sqrMagnitude > 0.001f)
                {
                    _birdRoots[i].rotation = Quaternion.LookRotation(tangent, Vector3.up);
                }

                // Natural glide + gentle wingbeat cycle
                float flap = Mathf.Sin(time * _birdFlapRates[i] + i * 1.3f) * 24f;
                _birdLeftWings[i].localRotation = Quaternion.Euler(0f, 0f, flap);
                _birdRightWings[i].localRotation = Quaternion.Euler(0f, 0f, -flap);
            }

            // 2. Aerodynamic speed / drafting wind streaks above 36 km/h or inside peloton slipstream
            bool showStreaks = speedKmh >= 36.0f || (draftSavingPct >= 14.0f && speedKmh >= 24.0f);
            float streakLen = Mathf.Clamp((speedKmh - 22.0f) * 0.085f, 1.0f, 3.6f);
            float travelRate = Mathf.Clamp(speedKmh * 0.055f, 1.2f, 4.5f);

            for (int i = 0; i < StreakCount; i++)
            {
                Transform s = _streaks[i];
                if (s.gameObject.activeSelf != showStreaks)
                {
                    s.gameObject.SetActive(showStreaks);
                }
                if (!showStreaks) continue;

                _streakProgress[i] += dt * travelRate * _streakSpeedMult[i];
                if (_streakProgress[i] > 1.0f) _streakProgress[i] -= 1.0f;

                float along = Mathf.Lerp(11.0f, -5.5f, _streakProgress[i]);
                Vector3 pos = riderPos + riderForward * along + riderRight * _streakLateral[i] + Vector3.up * _streakHeight[i];
                s.position = pos;
                if (riderForward.sqrMagnitude > 0.001f)
                {
                    s.rotation = Quaternion.LookRotation(riderForward, Vector3.up);
                }
                s.localScale = new Vector3(0.016f, 0.016f, streakLen);
            }
        }

        private Transform CreatePart(Transform parent, string name, Vector3 localPos, Vector3 localScale, Material mat)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = localScale;
            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = _quadMesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            return go.transform;
        }

        private static Mesh BuildSimpleBoxMesh()
        {
            GameObject tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Mesh src = tmp.GetComponent<MeshFilter>().sharedMesh;
            Mesh copy = Instantiate(src);
            copy.name = "Velo_AmbienceBox";
            Destroy(tmp);
            return copy;
        }

        private void OnDestroy()
        {
            if (_birdMat != null) Destroy(_birdMat);
            if (_streakMat != null) Destroy(_streakMat);
            if (_quadMesh != null) Destroy(_quadMesh);
        }
    }
}
