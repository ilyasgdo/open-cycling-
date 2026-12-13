using System;
using System.Threading.Tasks;
using TMPro;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Velo.Core.Data;
using Velo.Core.Simulation;
using Velo.Presentation.Assets;
using Velo.Presentation.Instancing;
using Velo.Presentation.Pooling;
using Velo.Procedural;

namespace Velo.Presentation.Sandbox
{
    /// <summary>
    /// Phase 01 Sandbox controller demonstrating:
    /// - 100 pooled avatars driven by Burst-compiled headless SimulationWorld
    /// - 5,000 GPU-instanced props rendered via InstancedPropBatcher
    /// - Live runtime swap between Theme_v1_Stylized and Theme_Debug_Primitive (0 gameplay code changes)
    /// - Zero-GC Update loop and Zero-GC TMP HUD
    /// </summary>
    public sealed class SandboxPhase01Bootstrap : MonoBehaviour
    {
        [Header("Themes (Addressables)")]
        [SerializeField] private ThemeCatalogSO _themeV1Stylized;
        [SerializeField] private ThemeCatalogSO _themeDebugPrimitive;

        [Header("Scene References")]
        [SerializeField] private Camera _mainCamera;
        [SerializeField] private Light _directionalLight;
        [SerializeField] private Volume _globalVolume;
        [SerializeField] private MeshRenderer _roadMeshRenderer;
        [SerializeField] private MeshFilter _roadMeshFilter;

        [Header("Zero-GC HUD (Optional)")]
        [SerializeField] private TMP_Text _hudStatsText;
        [SerializeField] private Button _swapThemeButton;

        [Header("Sandbox Parameters")]
        [SerializeField] private int _avatarCount = 100;
        [SerializeField] private int _instancedPropCount = 5000;
        [SerializeField] private float _ringRadiusMeters = 160.0f;
        [SerializeField] private float _roadWidthMeters = 7.0f;

        private AddressableAssetCatalog _assetCatalog;
        private SimulationWorld _simulationWorld;
        private CircularTrackEvaluator _trackEvaluator;
        private RiderVisualPool _riderPool;
        private InstancedPropBatcher _propBatcher;
        private ZeroGcTextFormatter _hudFormatter;
        private Transform _poolRoot;
        private Mesh _generatedRoadMesh;

        private bool _usingDebugTheme;
        private bool _isSwappingTheme;
        private bool _hasTmpSettings;
        private float _fpsAccumulator;
        private int _fpsFrames;
        private float _smoothedFps;
        private float _hudRefreshTimer;
        private float _cameraOrbitAngle;

        public IAssetCatalog AssetCatalog => _assetCatalog;
        public ISimulationReadView SimulationView => _simulationWorld;
        public InstancedPropBatcher PropBatcher => _propBatcher;
        public bool IsReady => _assetCatalog != null && _assetCatalog.IsThemeLoaded && !_isSwappingTheme;

        private async void Start()
        {
            await InitializeAsync();
        }

        public async Task InitializeAsync()
        {
            if (_mainCamera == null)
            {
                _mainCamera = Camera.main;
            }

            _hudFormatter = new ZeroGcTextFormatter(256);
            _assetCatalog = new AddressableAssetCatalog();
            _trackEvaluator = new CircularTrackEvaluator(_ringRadiusMeters);
            _simulationWorld = new SimulationWorld(_avatarCount, _trackEvaluator.TrackLengthMeters);
            _simulationWorld.InitializeSandboxPeloton(_avatarCount, _roadWidthMeters * 0.5f);

            GameObject poolRootGo = new GameObject("RiderVisualPool_Root");
            poolRootGo.transform.SetParent(transform, false);
            _poolRoot = poolRootGo.transform;
            _riderPool = new RiderVisualPool(_poolRoot, _avatarCount);

            _propBatcher = new InstancedPropBatcher();
            PopulateInstancedProps();
            BuildCircularRoadMesh();

            if (_swapThemeButton != null)
            {
                _swapThemeButton.onClick.AddListener(OnSwapThemeClicked);
            }

            ThemeCatalogSO initialTheme = _themeV1Stylized != null ? _themeV1Stylized : _themeDebugPrimitive;
            if (initialTheme != null)
            {
                _usingDebugTheme = initialTheme == _themeDebugPrimitive;
                await ApplyThemeAsync(initialTheme);
            }

            // Pre-warm TMP font & internal buffers at max capacity during init so steady-state Update allocates 0 B
            _hasTmpSettings = TMP_Settings.instance != null;
            if (_hudStatsText != null && _hasTmpSettings)
            {
                if (_hudStatsText.font == null)
                {
                    _hudStatsText.font = TMP_Settings.defaultFontAsset;
                }
                if (_hudStatsText.font != null)
                {
                    _hudFormatter.Clear();
                    for (int i = 0; i < 200; i++)
                    {
                        _hudFormatter.AppendChar('0');
                    }
                    _hudStatsText.SetCharArray(_hudFormatter.Buffer, 0, _hudFormatter.Length);
                    _hudStatsText.ForceMeshUpdate(true, true);
                }
            }
            _hudRefreshTimer = 0.25f;
            UpdateZeroGcHud(0.016f);
        }

        private void Update()
        {
            if (_simulationWorld == null || _isSwappingTheme)
            {
                return;
            }

            // Optional keyboard shortcut 'T' to swap theme at runtime (zero alloc)
            Keyboard kb = Keyboard.current;
            if (kb != null && kb.tKey.wasPressedThisFrame)
            {
                OnSwapThemeClicked();
                return;
            }

            ExecuteFramePipeline(Time.deltaTime);
        }

        /// <summary>
        /// Executes one complete runtime frame (60 Hz Burst simulation + pooled avatars +
        /// Burst-culled GPU Instancing + Zero-GC HUD). Guaranteed 0 B GC Alloc in steady state.
        /// </summary>
        public void ExecuteFramePipeline(float dt)
        {
            _simulationWorld.UpdateFrame(dt);

            if (_assetCatalog != null && _assetCatalog.IsThemeLoaded)
            {
                _riderPool.SyncFromSimulation(_simulationWorld, _trackEvaluator);
                UpdateFollowCamera(dt);
                _propBatcher.Render(_mainCamera, _assetCatalog);
            }

            UpdateZeroGcHud(dt);
        }

        public void OnSwapThemeClicked()
        {
            if (_isSwappingTheme)
            {
                return;
            }

            _ = ToggleThemeAsync();
        }

        public async Task ToggleThemeAsync()
        {
            if (_isSwappingTheme)
            {
                return;
            }

            ThemeCatalogSO target = _usingDebugTheme ? _themeV1Stylized : _themeDebugPrimitive;
            if (target == null)
            {
                return;
            }

            _usingDebugTheme = !_usingDebugTheme;
            await ApplyThemeAsync(target);
        }

        public async Task ApplyThemeAsync(ThemeCatalogSO theme)
        {
            if (theme == null || _assetCatalog == null)
            {
                return;
            }

            _isSwappingTheme = true;
            try
            {
                await _assetCatalog.LoadThemeAsync(theme);

                ThemeLightingProfileSO lighting = _assetCatalog.GetLightingProfile();
                if (lighting != null)
                {
                    lighting.ApplyToScene(_directionalLight, _globalVolume);
                    if (_mainCamera != null && lighting.SkyboxMaterial == null)
                    {
                        _mainCamera.clearFlags = CameraClearFlags.SolidColor;
                        _mainCamera.backgroundColor = lighting.CameraClearColor;
                    }
                }

                if (_roadMeshRenderer != null)
                {
                    Material roadMat = _assetCatalog.GetMaterial(AssetId.Road_Asphalt);
                    if (roadMat != null)
                    {
                        _roadMeshRenderer.sharedMaterial = roadMat;
                    }
                }

                _riderPool.RebuildForActiveTheme(_assetCatalog);
            }
            finally
            {
                _isSwappingTheme = false;
            }
        }

        private void UpdateFollowCamera(float dt)
        {
            if (_mainCamera == null || _simulationWorld.ActiveRiderCount <= 0)
            {
                return;
            }

            // Follow lead rider (index 0) from behind
            RiderSimState lead = _simulationWorld.CurrentStates[0];
            _trackEvaluator.EvaluatePose(lead.S, lead.LateralOffsetD, out float3 pos, out float3 fwd, out float3 up);

            _cameraOrbitAngle += dt * 0.05f;
            float3 camPos = pos - fwd * 9.5f + up * 4.2f;
            Transform camT = _mainCamera.transform;
            camT.position = new Vector3(camPos.x, camPos.y, camPos.z);
            Vector3 lookTarget = new Vector3(pos.x + fwd.x * 8.0f, pos.y + 1.4f, pos.z + fwd.z * 8.0f);
            camT.LookAt(lookTarget, Vector3.up);
        }

        private void UpdateZeroGcHud(float dt)
        {
            if (_hudStatsText == null)
            {
                return;
            }

            _fpsAccumulator += dt;
            _fpsFrames++;
            _hudRefreshTimer += dt;

            if (_hudRefreshTimer < 0.25f)
            {
                return;
            }

            _smoothedFps = _fpsAccumulator > 0.0f ? _fpsFrames / _fpsAccumulator : 0.0f;
            _fpsAccumulator = 0.0f;
            _fpsFrames = 0;
            _hudRefreshTimer = 0.0f;

            _hudFormatter.Clear()
                .AppendLiteral("VELO Phase 01 Sandbox\nFPS: ")
                .AppendFixed(_smoothedFps, 1)
                .AppendLiteral(" | Avatars: ")
                .AppendInt(_riderPool != null ? _riderPool.ActiveCount : 0)
                .AppendLiteral("\nProps Instanced: ")
                .AppendInt(_propBatcher != null ? _propBatcher.LastVisibleInstances : 0)
                .AppendLiteral(" / ")
                .AppendInt(_propBatcher != null ? _propBatcher.TotalInstanceCount : 0)
                .AppendLiteral(" (DrawCalls: ")
                .AppendInt(_propBatcher != null ? _propBatcher.LastSubmittedDrawCalls : 0)
                .AppendLiteral(")\nTheme: ")
                .AppendLiteral(_usingDebugTheme ? "Theme_Debug_Primitive" : "Theme_v1_Stylized")
                .AppendLiteral(" [Press T to swap]");

            if (_hudStatsText != null && _hasTmpSettings && _hudStatsText.font != null && !Application.isBatchMode)
            {
                _hudStatsText.SetCharArray(_hudFormatter.Buffer, 0, _hudFormatter.Length);
            }
        }

        private void PopulateInstancedProps()
        {
            // Partition 5,000 props into angular tiles around the ring for Burst frustum culling
            const int tileCount = 16;
            AssetId[] propIds = { AssetId.Env_Tree_Pine, AssetId.Env_Tree_Oak, AssetId.Env_Rock_Alpine };
            int propsPerTilePerAsset = math.max(1, _instancedPropCount / (tileCount * propIds.Length));

            Unity.Mathematics.Random rng = new Unity.Mathematics.Random(0x56454C4Fu); // Deterministic "VELO" seed
            float sectorArc = (math.PI * 2.0f) / tileCount;
            float innerExclusion = _ringRadiusMeters - _roadWidthMeters * 0.5f - 4.0f;
            float outerExclusion = _ringRadiusMeters + _roadWidthMeters * 0.5f + 4.0f;

            for (int t = 0; t < tileCount; t++)
            {
                float angleStart = t * sectorArc;
                float angleEnd = angleStart + sectorArc;

                for (int a = 0; a < propIds.Length; a++)
                {
                    AssetId assetId = propIds[a];
                    Matrix4x4[] matrices = new Matrix4x4[propsPerTilePerAsset];
                    Vector3 minB = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                    Vector3 maxB = new Vector3(float.MinValue, float.MinValue, float.MinValue);

                    for (int i = 0; i < propsPerTilePerAsset; i++)
                    {
                        float angle = rng.NextFloat(angleStart, angleEnd);
                        bool outside = rng.NextBool();
                        float radius = outside
                            ? rng.NextFloat(outerExclusion, _ringRadiusMeters + 120.0f)
                            : rng.NextFloat(20.0f, innerExclusion);

                        float x = math.cos(angle) * radius;
                        float z = math.sin(angle) * radius;
                        float scale = assetId == AssetId.Env_Rock_Alpine
                            ? rng.NextFloat(0.7f, 2.2f)
                            : rng.NextFloat(0.85f, 1.55f);
                        float rotY = rng.NextFloat(0.0f, 360.0f);

                        Vector3 pos = new Vector3(x, 0.0f, z);
                        Quaternion rot = Quaternion.Euler(0.0f, rotY, 0.0f);
                        matrices[i] = Matrix4x4.TRS(pos, rot, Vector3.one * scale);

                        minB = Vector3.Min(minB, pos - new Vector3(4f, 1f, 4f));
                        maxB = Vector3.Max(maxB, pos + new Vector3(4f, 12f, 4f));
                    }

                    Bounds bounds = new Bounds();
                    bounds.SetMinMax(minB, maxB);
                    _propBatcher.AddTileBatch(assetId, t, matrices, propsPerTilePerAsset, bounds);
                }
            }
        }

        private void BuildCircularRoadMesh()
        {
            if (_roadMeshFilter == null)
            {
                GameObject roadGo = new GameObject("Sandbox_RoadRing");
                roadGo.transform.SetParent(transform, false);
                _roadMeshFilter = roadGo.AddComponent<MeshFilter>();
                _roadMeshRenderer = roadGo.AddComponent<MeshRenderer>();
            }

            const int segments = 180;
            float halfW = _roadWidthMeters * 0.5f;
            Vector3[] verts = new Vector3[(segments + 1) * 2];
            Vector3[] normals = new Vector3[verts.Length];
            Vector2[] uvs = new Vector2[verts.Length];
            int[] tris = new int[segments * 6];

            for (int i = 0; i <= segments; i++)
            {
                float t = (float)i / segments;
                double s = t * _trackEvaluator.TrackLengthMeters;
                _trackEvaluator.EvaluatePose(s, -halfW, out float3 innerPos, out _, out _);
                _trackEvaluator.EvaluatePose(s, +halfW, out float3 outerPos, out _, out _);

                int vIdx = i * 2;
                verts[vIdx] = new Vector3(innerPos.x, 0.02f, innerPos.z);
                verts[vIdx + 1] = new Vector3(outerPos.x, 0.02f, outerPos.z);
                normals[vIdx] = Vector3.up;
                normals[vIdx + 1] = Vector3.up;
                uvs[vIdx] = new Vector2(0.0f, (float)(s / 8.0));
                uvs[vIdx + 1] = new Vector2(1.0f, (float)(s / 8.0));

                if (i < segments)
                {
                    int tIdx = i * 6;
                    tris[tIdx] = vIdx;
                    tris[tIdx + 1] = vIdx + 2;
                    tris[tIdx + 2] = vIdx + 1;
                    tris[tIdx + 3] = vIdx + 1;
                    tris[tIdx + 4] = vIdx + 2;
                    tris[tIdx + 5] = vIdx + 3;
                }
            }

            _generatedRoadMesh = new Mesh { name = "Sandbox_CircularRoad" };
            _generatedRoadMesh.vertices = verts;
            _generatedRoadMesh.normals = normals;
            _generatedRoadMesh.uv = uvs;
            _generatedRoadMesh.triangles = tris;
            _generatedRoadMesh.RecalculateBounds();
            _roadMeshFilter.sharedMesh = _generatedRoadMesh;
        }

        private void OnDestroy()
        {
            if (_swapThemeButton != null)
            {
                _swapThemeButton.onClick.RemoveListener(OnSwapThemeClicked);
            }

            _propBatcher?.Dispose();
            _riderPool?.Dispose();
            _simulationWorld?.Dispose();
            _assetCatalog?.Dispose();

            if (_generatedRoadMesh != null)
            {
                Destroy(_generatedRoadMesh);
            }
        }
    }
}
