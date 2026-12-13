using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UI;
using Velo.Core.Data;
using Velo.Core.Simulation;
using Velo.Procedural;

namespace Velo.Presentation.UI
{
    /// <summary>
    /// Zero-GC floating 3D-projected peloton rider nameplates overlay (Zwift/Rouvy AAA polish).
    /// Displays up to 8 closest peloton riders ahead (`5 m .. 85 m` in view) with pre-cached
    /// rider badge strings and live `W/kg` tags — ZERO string allocations per frame!
    /// </summary>
    public sealed class PelotonNameplateOverlay : MonoBehaviour
    {
        private const int MaxVisiblePlates = 8;
        private const int MaxCachedRiderId = 160;
        private const int MaxCachedWkgTenths = 90; // 0.0 .. 9.0 W/kg

        private RectTransform _container;
        private RectTransform[] _plateRects;
        private GameObject[] _plateObjects;
        private Text[] _plateNameTexts;
        private Text[] _plateWkgTexts;
        private Image[] _plateBgImages;

        private string[] _cachedRiderNames;
        private string[] _cachedWkgLabels;
        private int[] _selectedIndices;
        private float[] _selectedDistSq;
        private Vector3[] _selectedWorldPos;
        private bool _initialized;

        public void Initialize(RectTransform hudCanvasRoot, Font font)
        {
            if (_initialized || hudCanvasRoot == null) return;
            _initialized = true;

            // Pre-allocate all display strings once at startup -> strictly 0 B GC Alloc in Update!
            _cachedRiderNames = new string[MaxCachedRiderId + 1];
            for (int i = 0; i <= MaxCachedRiderId; i++)
            {
                _cachedRiderNames[i] = i == 2 ? "PACER PRO" : $"R#{i}";
            }

            _cachedWkgLabels = new string[MaxCachedWkgTenths + 1];
            for (int w = 0; w <= MaxCachedWkgTenths; w++)
            {
                float val = w * 0.1f;
                _cachedWkgLabels[w] = $"{val:F1} W/kg";
            }

            _selectedIndices = new int[MaxVisiblePlates];
            _selectedDistSq = new float[MaxVisiblePlates];
            _selectedWorldPos = new Vector3[MaxVisiblePlates];

            GameObject containerGo = new GameObject("PelotonNameplates_Overlay");
            containerGo.transform.SetParent(hudCanvasRoot, false);
            // Put behind HUD panels so nameplates never cover power/speed cards!
            containerGo.transform.SetAsFirstSibling();

            _container = containerGo.AddComponent<RectTransform>();
            _container.anchorMin = Vector2.zero;
            _container.anchorMax = Vector2.one;
            _container.offsetMin = Vector2.zero;
            _container.offsetMax = Vector2.zero;

            _plateRects = new RectTransform[MaxVisiblePlates];
            _plateObjects = new GameObject[MaxVisiblePlates];
            _plateNameTexts = new Text[MaxVisiblePlates];
            _plateWkgTexts = new Text[MaxVisiblePlates];
            _plateBgImages = new Image[MaxVisiblePlates];

            Font useFont = font != null ? font : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            for (int i = 0; i < MaxVisiblePlates; i++)
            {
                GameObject pill = new GameObject($"RiderPlate_{i}");
                pill.transform.SetParent(_container, false);
                RectTransform rt = pill.AddComponent<RectTransform>();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.zero;
                rt.pivot = new Vector2(0.5f, 0.0f);
                rt.sizeDelta = new Vector2(120f, 22f);

                Image bg = pill.AddComponent<Image>();
                bg.color = new Color(0.06f, 0.09f, 0.14f, 0.72f);
                bg.raycastTarget = false;

                // Left tag: Rider ID / Pacer
                GameObject nameGo = new GameObject("Name");
                nameGo.transform.SetParent(pill.transform, false);
                RectTransform nameRt = nameGo.AddComponent<RectTransform>();
                nameRt.anchorMin = new Vector2(0f, 0f);
                nameRt.anchorMax = new Vector2(0.48f, 1f);
                nameRt.offsetMin = new Vector2(5f, 0f);
                nameRt.offsetMax = new Vector2(-2f, 0f);
                Text nameTxt = nameGo.AddComponent<Text>();
                nameTxt.font = useFont;
                nameTxt.fontSize = 11;
                nameTxt.fontStyle = FontStyle.Bold;
                nameTxt.alignment = TextAnchor.MiddleLeft;
                nameTxt.color = new Color(0.95f, 0.97f, 1f, 0.96f);
                nameTxt.raycastTarget = false;

                // Right tag: W/kg
                GameObject wkgGo = new GameObject("Wkg");
                wkgGo.transform.SetParent(pill.transform, false);
                RectTransform wkgRt = wkgGo.AddComponent<RectTransform>();
                wkgRt.anchorMin = new Vector2(0.48f, 0f);
                wkgRt.anchorMax = new Vector2(1f, 1f);
                wkgRt.offsetMin = new Vector2(2f, 0f);
                wkgRt.offsetMax = new Vector2(-5f, 0f);
                Text wkgTxt = wkgGo.AddComponent<Text>();
                wkgTxt.font = useFont;
                wkgTxt.fontSize = 11;
                wkgTxt.fontStyle = FontStyle.Bold;
                wkgTxt.alignment = TextAnchor.MiddleRight;
                wkgTxt.color = new Color(1.0f, 0.72f, 0.22f, 0.98f);
                wkgTxt.raycastTarget = false;

                pill.SetActive(false);

                _plateRects[i] = rt;
                _plateObjects[i] = pill;
                _plateNameTexts[i] = nameTxt;
                _plateWkgTexts[i] = wkgTxt;
                _plateBgImages[i] = bg;
            }
        }

        public void HideAll()
        {
            if (!_initialized) return;
            for (int i = 0; i < MaxVisiblePlates; i++)
            {
                if (_plateObjects[i].activeSelf)
                    _plateObjects[i].SetActive(false);
            }
        }

        /// <summary>
        /// Projects the 8 nearest peloton riders onto screen space with strictly 0 B GC Alloc.
        /// </summary>
        public void UpdateZeroGc(
            Camera cam,
            ISimulationReadView simulation,
            ITrackEvaluator track,
            uint localRiderId,
            double localS,
            Vector3 localRiderPos,
            bool showOverlay)
        {
            if (!_initialized) return;
            if (!showOverlay || cam == null || simulation == null || track == null || simulation.ActiveRiderCount <= 1)
            {
                HideAll();
                return;
            }

            NativeArray<RiderSimState>.ReadOnly riders = simulation.CurrentStates;
            int activeCount = simulation.ActiveRiderCount;

            int found = 0;
            float minDistSq = 4.5f * 4.5f;
            float maxDistSq = 82.0f * 82.0f;

            for (int i = 0; i < activeCount; i++)
            {
                RiderSimState r = riders[i];
                if (r.RiderId == localRiderId) continue;

                // Fast curvilinear cull before evaluating 3D track pose
                double ds = r.S - localS;
                if (ds < -12.0 || ds > 90.0) continue;

                track.EvaluatePose(r.S, r.LateralOffsetD, out float3 rPos, out _, out _);
                float dx = rPos.x - localRiderPos.x;
                float dy = rPos.y - localRiderPos.y;
                float dz = rPos.z - localRiderPos.z;
                float dSq = dx * dx + dy * dy + dz * dz;
                if (dSq < minDistSq || dSq > maxDistSq) continue;

                Vector3 wp = new Vector3(rPos.x, rPos.y + 2.08f, rPos.z);

                if (found < MaxVisiblePlates)
                {
                    _selectedIndices[found] = i;
                    _selectedDistSq[found] = dSq;
                    _selectedWorldPos[found] = wp;
                    found++;
                }
                else
                {
                    int worstSlot = 0;
                    float worstDist = _selectedDistSq[0];
                    for (int k = 1; k < MaxVisiblePlates; k++)
                    {
                        if (_selectedDistSq[k] > worstDist)
                        {
                            worstDist = _selectedDistSq[k];
                            worstSlot = k;
                        }
                    }
                    if (dSq < worstDist)
                    {
                        _selectedIndices[worstSlot] = i;
                        _selectedDistSq[worstSlot] = dSq;
                        _selectedWorldPos[worstSlot] = wp;
                    }
                }
            }

            float screenW = Screen.width;
            float screenH = Screen.height;
            float canvasW = _container.rect.width;
            float canvasH = _container.rect.height;
            if (screenW <= 1f || screenH <= 1f || canvasW <= 1f || canvasH <= 1f)
            {
                HideAll();
                return;
            }

            float scaleX = canvasW / screenW;
            float scaleY = canvasH / screenH;

            for (int slot = 0; slot < MaxVisiblePlates; slot++)
            {
                if (slot >= found)
                {
                    if (_plateObjects[slot].activeSelf) _plateObjects[slot].SetActive(false);
                    continue;
                }

                RiderSimState r = riders[_selectedIndices[slot]];
                Vector3 sp = cam.WorldToScreenPoint(_selectedWorldPos[slot]);

                // Hide if behind camera or overlapping top/bottom HUD margins
                if (sp.z < 3.5f || sp.x < 75f || sp.x > screenW - 75f || sp.y < 95f || sp.y > screenH - 125f)
                {
                    if (_plateObjects[slot].activeSelf) _plateObjects[slot].SetActive(false);
                    continue;
                }

                if (!_plateObjects[slot].activeSelf) _plateObjects[slot].SetActive(true);

                _plateRects[slot].anchoredPosition = new Vector2(sp.x * scaleX, sp.y * scaleY);

                float tScale = math.clamp(1.06f - (sp.z / 95f) * 0.36f, 0.72f, 1.0f);
                _plateRects[slot].localScale = new Vector3(tScale, tScale, 1f);

                int idClamped = (int)math.min(r.RiderId, (uint)MaxCachedRiderId);
                string nameStr = _cachedRiderNames[idClamped];
                if (!ReferenceEquals(_plateNameTexts[slot].text, nameStr))
                    _plateNameTexts[slot].text = nameStr;

                float wkg = r.PowerWatts / 75.0f;
                int wkgIdx = math.clamp((int)math.round(wkg * 10f), 0, MaxCachedWkgTenths);
                string wkgStr = _cachedWkgLabels[wkgIdx];
                if (!ReferenceEquals(_plateWkgTexts[slot].text, wkgStr))
                    _plateWkgTexts[slot].text = wkgStr;

                Color bgCol = r.RiderId == 2u
                    ? new Color(0.08f, 0.34f, 0.68f, 0.84f)
                    : (wkg >= 4.2f ? new Color(0.45f, 0.14f, 0.08f, 0.80f) : new Color(0.06f, 0.09f, 0.14f, 0.72f));
                _plateBgImages[slot].color = bgCol;
            }
        }
    }
}
