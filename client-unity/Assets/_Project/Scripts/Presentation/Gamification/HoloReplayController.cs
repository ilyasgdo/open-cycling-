using System;
using System.Collections.Generic;
using System.IO;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;
using Velo.Procedural;

namespace Velo.Presentation.Gamification
{
    [Serializable]
    public struct HoloSamplePoint
    {
        public float ElapsedSec;
        public double S;
        public float LateralD;
        public float SpeedMps;
    }

    [Serializable]
    public sealed class HoloReplayRecord
    {
        public uint SegmentId;
        public string RouteKey = string.Empty;
        public double BestTimeSec;
        public List<HoloSamplePoint> Samples = new List<HoloSamplePoint>();
    }

    [Serializable]
    public sealed class HoloReplayArchive
    {
        public int SchemaVersion = 1;
        public List<HoloReplayRecord> Records = new List<HoloReplayRecord>();
    }

    /// <summary>
    /// Sprint E HoloReplay (PR Ghost Avatar):
    /// - Records local rider segment efforts at 2 Hz into a pre-allocated buffer (0 B GC during ride)
    /// - Persists best PR traces to `velo_holoreplays.json`
    /// - Replays a translucent glowing cyan holographic cyclist along your PR (or virtual target PR)
    ///   whenever you enter a timed segment, reporting exact live meter gap (`GhostLeadMeters`).
    /// </summary>
    public sealed class HoloReplayController : IDisposable
    {
        private const int MaxRecordedSamples = 1200; // Up to 10 minutes per segment @ 2 Hz
        private const float RecordIntervalSec = 0.5f;

        private readonly string _archivePath;
        private readonly Transform _parentRoot;
        private readonly HoloSamplePoint[] _recordScratch = new HoloSamplePoint[MaxRecordedSamples];
        private HoloReplayArchive _archive = new HoloReplayArchive();

        private GameObject _ghostRoot;
        private Transform _ghostTransform;
        private Material _holoMaterial;
        private bool _ghostVisible;

        private bool _isRecording;
        private uint _recordingSegmentId;
        private string _activeRouteKey = "default";
        private double _recordingStartSec;
        private float _recordAccum;
        private int _recordCount;

        private HoloReplayRecord _activePlaybackRecord;
        private double _playbackStartSec;
        private bool _hasActiveGhost;
        private float _ghostLeadMeters; // Positive = ghost is ahead of local rider, negative = you are ahead!
        private bool _disposed;

        public bool IsGhostActive => _hasActiveGhost;
        public float GhostLeadMeters => _ghostLeadMeters;
        public int SavedPrCount => _archive.Records.Count;

        public HoloReplayController(Transform parentRoot, string archivePath)
        {
            _parentRoot = parentRoot;
            _archivePath = archivePath;
            LoadArchive();
            BuildHologramGhostVisual();
        }

        public void SetActiveRouteKey(string routeKey)
        {
            _activeRouteKey = string.IsNullOrEmpty(routeKey) ? "default" : routeKey;
            StopGhostPlayback();
            _isRecording = false;
        }

        /// <summary>
        /// Zero-GC per-frame update synchronized with `SegmentTimerEngine.LiveState`.
        /// </summary>
        public void Tick(
            float dt,
            double rideClockSec,
            in RiderSimState localState,
            in Velo.Core.Data.Gamification.LiveSegmentTimingState liveSeg,
            ITrackEvaluator track)
        {
            if (_disposed || track == null) return;

            if (liveSeg.IsActive)
            {
                if (!_isRecording || _recordingSegmentId != liveSeg.SegmentId)
                {
                    BeginSegmentAttempt(liveSeg.SegmentId, rideClockSec - liveSeg.ElapsedSeconds, localState.S);
                }

                // 1. Record local attempt at 2 Hz (strictly 0 B GC)
                _recordAccum += dt;
                if (_recordAccum >= RecordIntervalSec && _recordCount < MaxRecordedSamples)
                {
                    _recordAccum -= RecordIntervalSec;
                    _recordScratch[_recordCount++] = new HoloSamplePoint
                    {
                        ElapsedSec = (float)liveSeg.ElapsedSeconds,
                        S = localState.S,
                        LateralD = localState.LateralOffsetD,
                        SpeedMps = localState.SpeedMps
                    };
                }

                // 2. Drive translucent Hologram PR ghost
                if (_activePlaybackRecord != null && _activePlaybackRecord.Samples.Count >= 2)
                {
                    double ghostTime = rideClockSec - _playbackStartSec;
                    EvaluatePlayback(_activePlaybackRecord, ghostTime, out double ghostS, out float ghostD);
                    track.EvaluatePose(ghostS, ghostD + 0.65f, out float3 pos, out float3 fwd, out float3 up);
                    PositionGhost(in pos, in fwd, in up);
                    _ghostLeadMeters = (float)(ghostS - localState.S);
                    _hasActiveGhost = true;
                }
                else
                {
                    SetGhostVisible(false);
                    _hasActiveGhost = false;
                }
            }
            else
            {
                if (_isRecording)
                {
                    _isRecording = false;
                }
                StopGhostPlayback();
            }
        }

        /// <summary>
        /// Called only on the rare frame when a segment finishes; saves the new PR trace if faster!
        /// </summary>
        public bool OnSegmentCompleted(uint segmentId, double elapsedSeconds)
        {
            if (!_isRecording || _recordingSegmentId != segmentId || _recordCount < 2 || elapsedSeconds <= 0.5)
            {
                _isRecording = false;
                return false;
            }

            _isRecording = false;
            HoloReplayRecord existing = FindRecord(_activeRouteKey, segmentId);
            if (existing != null && existing.BestTimeSec <= elapsedSeconds)
            {
                return false;
            }

            List<HoloSamplePoint> savedSamples = new List<HoloSamplePoint>(_recordCount);
            for (int i = 0; i < _recordCount; i++)
            {
                savedSamples.Add(_recordScratch[i]);
            }

            if (existing != null)
            {
                existing.BestTimeSec = elapsedSeconds;
                existing.Samples = savedSamples;
            }
            else
            {
                _archive.Records.Add(new HoloReplayRecord
                {
                    SegmentId = segmentId,
                    RouteKey = _activeRouteKey,
                    BestTimeSec = elapsedSeconds,
                    Samples = savedSamples
                });
            }

            SaveArchive();
            return true;
        }

        private void BeginSegmentAttempt(uint segmentId, double startSec, double startS)
        {
            _isRecording = true;
            _recordingSegmentId = segmentId;
            _recordingStartSec = startSec;
            _recordAccum = 0.0f;
            _recordCount = 1;
            _recordScratch[0] = new HoloSamplePoint { ElapsedSec = 0.0f, S = startS, LateralD = 1.0f, SpeedMps = 8.0f };

            _activePlaybackRecord = FindRecord(_activeRouteKey, segmentId);
            _playbackStartSec = startSec;
        }

        private HoloReplayRecord FindRecord(string routeKey, uint segmentId)
        {
            for (int i = 0; i < _archive.Records.Count; i++)
            {
                HoloReplayRecord r = _archive.Records[i];
                if (r.SegmentId == segmentId && string.Equals(r.RouteKey, routeKey, StringComparison.Ordinal))
                {
                    return r;
                }
            }
            return null;
        }

        private static void EvaluatePlayback(HoloReplayRecord rec, double elapsedSec, out double s, out float d)
        {
            List<HoloSamplePoint> list = rec.Samples;
            if (elapsedSec <= list[0].ElapsedSec)
            {
                s = list[0].S;
                d = list[0].LateralD;
                return;
            }
            int lastIdx = list.Count - 1;
            if (elapsedSec >= list[lastIdx].ElapsedSec)
            {
                s = list[lastIdx].S;
                d = list[lastIdx].LateralD;
                return;
            }

            // Linear bracket scan (fast, small list, 0 B GC)
            for (int i = 1; i < list.Count; i++)
            {
                if (list[i].ElapsedSec >= elapsedSec)
                {
                    HoloSamplePoint a = list[i - 1];
                    HoloSamplePoint b = list[i];
                    float span = math.max(0.001f, b.ElapsedSec - a.ElapsedSec);
                    float t = math.saturate((float)(elapsedSec - a.ElapsedSec) / span);
                    s = a.S + (b.S - a.S) * t;
                    d = math.lerp(a.LateralD, b.LateralD, t);
                    return;
                }
            }

            s = list[lastIdx].S;
            d = list[lastIdx].LateralD;
        }

        private void PositionGhost(in float3 pos, in float3 fwd, in float3 up)
        {
            if (_ghostTransform == null) return;
            SetGhostVisible(true);
            _ghostTransform.position = new Vector3(pos.x, pos.y, pos.z);
            Vector3 f = new Vector3(fwd.x, fwd.y, fwd.z);
            Vector3 u = new Vector3(up.x, up.y, up.z);
            if (f.sqrMagnitude > 1e-6f)
            {
                _ghostTransform.rotation = Quaternion.LookRotation(f, u);
            }
        }

        private void StopGhostPlayback()
        {
            _activePlaybackRecord = null;
            _hasActiveGhost = false;
            _ghostLeadMeters = 0.0f;
            SetGhostVisible(false);
        }

        private void SetGhostVisible(bool visible)
        {
            if (_ghostRoot != null && _ghostVisible != visible)
            {
                _ghostVisible = visible;
                _ghostRoot.SetActive(visible);
            }
        }

        private void BuildHologramGhostVisual()
        {
            Shader s = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            if (s != null)
            {
                _holoMaterial = new Material(s) { name = "Velo_HoloReplay_Cyan" };
                Color holoCyan = new Color(0.15f, 0.92f, 1.0f, 0.55f);
                if (_holoMaterial.HasProperty("_BaseColor")) _holoMaterial.SetColor("_BaseColor", holoCyan);
                if (_holoMaterial.HasProperty("_Color")) _holoMaterial.SetColor("_Color", holoCyan);
                if (_holoMaterial.HasProperty("_Surface")) _holoMaterial.SetFloat("_Surface", 1.0f); // Transparent
                _holoMaterial.renderQueue = 3000;
            }

            _ghostRoot = new GameObject("HoloReplay_PR_Ghost");
            if (_parentRoot != null) _ghostRoot.transform.SetParent(_parentRoot, false);
            _ghostTransform = _ghostRoot.transform;

            AddHoloPart("Frame", PrimitiveType.Cube, new Vector3(0f, 0.68f, 0.02f), new Vector3(0.06f, 0.36f, 1.05f));
            AddHoloPart("FrontWheel", PrimitiveType.Cylinder, new Vector3(0f, 0.34f, 0.54f), new Vector3(0.66f, 0.025f, 0.66f), Quaternion.Euler(0f, 0f, 90f));
            AddHoloPart("RearWheel", PrimitiveType.Cylinder, new Vector3(0f, 0.34f, -0.52f), new Vector3(0.66f, 0.025f, 0.66f), Quaternion.Euler(0f, 0f, 90f));
            AddHoloPart("Torso", PrimitiveType.Capsule, new Vector3(0f, 1.26f, -0.06f), new Vector3(0.36f, 0.42f, 0.24f), Quaternion.Euler(32f, 0f, 0f));
            AddHoloPart("Helmet", PrimitiveType.Sphere, new Vector3(0f, 1.62f, 0.14f), new Vector3(0.24f, 0.20f, 0.34f));
            // Glowing vertical Holo beacon ring underneath
            AddHoloPart("HoloRing", PrimitiveType.Cylinder, new Vector3(0f, 0.05f, 0f), new Vector3(1.5f, 0.02f, 1.5f));

            _ghostRoot.SetActive(false);
            _ghostVisible = false;
        }

        private void AddHoloPart(string name, PrimitiveType prim, Vector3 pos, Vector3 scale, Quaternion? rot = null)
        {
            GameObject go = GameObject.CreatePrimitive(prim);
            go.name = name;
            Collider c = go.GetComponent<Collider>();
            if (c != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(c);
                else UnityEngine.Object.DestroyImmediate(c);
            }
            go.transform.SetParent(_ghostTransform, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            if (rot.HasValue) go.transform.localRotation = rot.Value;
            MeshRenderer mr = go.GetComponent<MeshRenderer>();
            if (mr != null && _holoMaterial != null)
            {
                mr.sharedMaterial = _holoMaterial;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        private void LoadArchive()
        {
            if (string.IsNullOrEmpty(_archivePath) || !File.Exists(_archivePath)) return;
            try
            {
                HoloReplayArchive loaded = JsonUtility.FromJson<HoloReplayArchive>(File.ReadAllText(_archivePath));
                if (loaded != null && loaded.Records != null) _archive = loaded;
            }
            catch (Exception)
            {
                _archive = new HoloReplayArchive();
            }
        }

        private void SaveArchive()
        {
            if (string.IsNullOrEmpty(_archivePath)) return;
            try
            {
                string dir = Path.GetDirectoryName(_archivePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(_archivePath, JsonUtility.ToJson(_archive, prettyPrint: false));
            }
            catch (Exception)
            {
                // Ignore disk failure
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ghostRoot != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_ghostRoot);
                else UnityEngine.Object.DestroyImmediate(_ghostRoot);
            }
            if (_holoMaterial != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_holoMaterial);
                else UnityEngine.Object.DestroyImmediate(_holoMaterial);
            }
        }
    }
}
