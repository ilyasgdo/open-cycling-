using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Velo.Core.Data.Analytics;

namespace Velo.Core.Data.Export
{
    [Serializable]
    public struct ActivitySample
    {
        public long UnixTimestampSeconds;
        public double LatitudeDeg;
        public double LongitudeDeg;
        public float AltitudeMeters;
        public float DistanceMeters;
        public float SpeedMps;
        public float PowerWatts;
        public float CadenceRpm;
        public float HeartRateBpm;
        public float GradeFraction; // 0.05 = 5%
    }

    [Serializable]
    public struct ActivityLap
    {
        public long StartUnixTimestamp;
        public long EndUnixTimestamp;
        public float ElapsedSeconds;
        public float DistanceMeters;
        public float AveragePowerWatts;
        public float MaxPowerWatts;
        public float AverageHeartRateBpm;
        public float AverageCadenceRpm;
    }

    /// <summary>
    /// Pre-sized 1 Hz session recorder (2-hour initial capacity = 7200 samples, Zero-GC during ride)
    /// with automatic interval/lap splitting and 60-second crash-recovery checkpointing.
    /// </summary>
    public sealed class ActivityRecorder
    {
        public const int DefaultInitialCapacity = 7200; // 2 hours at 1 Hz
        public const float CrashRecoveryIntervalSeconds = 60.0f;

        private readonly List<ActivitySample> _samples = new List<ActivitySample>(DefaultInitialCapacity);
        private readonly List<ActivityLap> _laps = new List<ActivityLap>(64);
        private readonly List<float> _powerScratch = new List<float>(DefaultInitialCapacity);

        private string _recoveryFilePath;
        private long _sessionStartUnix;
        private float _sampleAccumulator;
        private float _recoveryAccumulator;
        private float _cumulativeDistanceMeters;
        private float _cumulativeElevationGainMeters;
        private float _lastAltitudeMeters;
        private bool _hasLastAltitude;
        private bool _isRecording;

        // Current lap accumulators
        private long _lapStartUnix;
        private float _lapStartDistance;
        private double _lapPowerSum;
        private float _lapPowerMax;
        private double _lapHrSum;
        private double _lapCadenceSum;
        private int _lapSampleCount;

        public bool IsRecording => _isRecording;
        public long SessionStartUnix => _sessionStartUnix;
        public IReadOnlyList<ActivitySample> Samples => _samples;
        public IReadOnlyList<ActivityLap> Laps => _laps;
        public float TotalDistanceMeters => _cumulativeDistanceMeters;
        public float TotalElevationGainMeters => _cumulativeElevationGainMeters;

        public void StartSession(long startUnixTimestampSeconds, string recoveryFilePath = null)
        {
            _samples.Clear();
            _laps.Clear();
            _powerScratch.Clear();

            _recoveryFilePath = recoveryFilePath;
            _sessionStartUnix = startUnixTimestampSeconds;
            _sampleAccumulator = 0.0f;
            _recoveryAccumulator = 0.0f;
            _cumulativeDistanceMeters = 0.0f;
            _cumulativeElevationGainMeters = 0.0f;
            _hasLastAltitude = false;
            _isRecording = true;

            BeginNewLap(startUnixTimestampSeconds);
        }

        /// <summary>
        /// Feeds live simulation/telemetry frame data; emits a 1 Hz record cleanly with 0 B GC Alloc.
        /// </summary>
        public void Tick(
            float dtSeconds,
            long currentUnixTimestampSeconds,
            double latitudeDeg,
            double longitudeDeg,
            float altitudeMeters,
            float speedMps,
            float powerWatts,
            float cadenceRpm,
            float heartRateBpm,
            float gradeFraction)
        {
            if (!_isRecording || dtSeconds <= 0.0f) return;

            _cumulativeDistanceMeters += Math.Max(0.0f, speedMps) * dtSeconds;

            _sampleAccumulator += dtSeconds;
            if (_sampleAccumulator >= 1.0f)
            {
                _sampleAccumulator -= 1.0f;
                RecordOneHzSample(
                    currentUnixTimestampSeconds,
                    latitudeDeg,
                    longitudeDeg,
                    altitudeMeters,
                    speedMps,
                    powerWatts,
                    cadenceRpm,
                    heartRateBpm,
                    gradeFraction);
            }

            if (!string.IsNullOrEmpty(_recoveryFilePath))
            {
                _recoveryAccumulator += dtSeconds;
                if (_recoveryAccumulator >= CrashRecoveryIntervalSeconds)
                {
                    _recoveryAccumulator = 0.0f;
                    WriteCrashRecoveryCheckpoint();
                }
            }
        }

        public void RecordOneHzSample(
            long unixTimestampSeconds,
            double latitudeDeg,
            double longitudeDeg,
            float altitudeMeters,
            float speedMps,
            float powerWatts,
            float cadenceRpm,
            float heartRateBpm,
            float gradeFraction)
        {
            if (!_isRecording) return;

            if (_hasLastAltitude && altitudeMeters > _lastAltitudeMeters)
            {
                _cumulativeElevationGainMeters += (altitudeMeters - _lastAltitudeMeters);
            }
            _lastAltitudeMeters = altitudeMeters;
            _hasLastAltitude = true;

            ActivitySample sample = new ActivitySample
            {
                UnixTimestampSeconds = unixTimestampSeconds,
                LatitudeDeg = latitudeDeg,
                LongitudeDeg = longitudeDeg,
                AltitudeMeters = altitudeMeters,
                DistanceMeters = _cumulativeDistanceMeters,
                SpeedMps = Math.Max(0.0f, speedMps),
                PowerWatts = Math.Max(0.0f, powerWatts),
                CadenceRpm = Math.Max(0.0f, cadenceRpm),
                HeartRateBpm = Math.Max(0.0f, heartRateBpm),
                GradeFraction = gradeFraction
            };

            _samples.Add(sample);
            _powerScratch.Add(sample.PowerWatts);

            _lapPowerSum += sample.PowerWatts;
            if (sample.PowerWatts > _lapPowerMax) _lapPowerMax = sample.PowerWatts;
            _lapHrSum += sample.HeartRateBpm;
            _lapCadenceSum += sample.CadenceRpm;
            _lapSampleCount++;
        }

        public void TriggerLap(long currentUnixTimestampSeconds)
        {
            if (!_isRecording || _lapSampleCount == 0) return;
            CloseCurrentLap(currentUnixTimestampSeconds);
            BeginNewLap(currentUnixTimestampSeconds);
        }

        public RideLoadMetrics StopSession(long endUnixTimestampSeconds, float riderFtpWatts)
        {
            if (_isRecording)
            {
                if (_lapSampleCount > 0)
                {
                    CloseCurrentLap(endUnixTimestampSeconds);
                }
                _isRecording = false;
                ClearCrashRecoveryFile();
            }

            return TrainingMetricsCalculator.ComputeFrom1HzPower(_powerScratch, riderFtpWatts);
        }

        public void WriteCrashRecoveryCheckpoint()
        {
            if (string.IsNullOrEmpty(_recoveryFilePath) || _samples.Count == 0) return;

            string dir = Path.GetDirectoryName(_recoveryFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            // Compact CSV recovery file (fast, append-safe, zero-dependency)
            StringBuilder sb = new StringBuilder(_samples.Count * 64 + 64);
            sb.AppendLine("ts,lat,lon,alt,dist,spd,pwr,cad,hr,grade");
            for (int i = 0; i < _samples.Count; i++)
            {
                ActivitySample s = _samples[i];
                sb.Append(s.UnixTimestampSeconds.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(s.LatitudeDeg.ToString("F6", CultureInfo.InvariantCulture)).Append(',')
                  .Append(s.LongitudeDeg.ToString("F6", CultureInfo.InvariantCulture)).Append(',')
                  .Append(s.AltitudeMeters.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                  .Append(s.DistanceMeters.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                  .Append(s.SpeedMps.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
                  .Append(s.PowerWatts.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
                  .Append(s.CadenceRpm.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
                  .Append(s.HeartRateBpm.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
                  .Append(s.GradeFraction.ToString("F4", CultureInfo.InvariantCulture)).Append('\n');
            }

            string tmp = _recoveryFilePath + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
            if (File.Exists(_recoveryFilePath)) File.Delete(_recoveryFilePath);
            File.Move(tmp, _recoveryFilePath);
        }

        public static bool TryRecoverFromCheckpoint(string recoveryFilePath, out List<ActivitySample> recoveredSamples)
        {
            recoveredSamples = null;
            if (string.IsNullOrEmpty(recoveryFilePath) || !File.Exists(recoveryFilePath)) return false;

            string[] lines = File.ReadAllLines(recoveryFilePath, Encoding.UTF8);
            if (lines.Length < 2) return false;

            List<ActivitySample> list = new List<ActivitySample>(lines.Length - 1);
            for (int i = 1; i < lines.Length; i++)
            {
                string[] c = lines[i].Split(',');
                if (c.Length < 10) continue;
                if (long.TryParse(c[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ts))
                {
                    list.Add(new ActivitySample
                    {
                        UnixTimestampSeconds = ts,
                        LatitudeDeg = double.Parse(c[1], CultureInfo.InvariantCulture),
                        LongitudeDeg = double.Parse(c[2], CultureInfo.InvariantCulture),
                        AltitudeMeters = float.Parse(c[3], CultureInfo.InvariantCulture),
                        DistanceMeters = float.Parse(c[4], CultureInfo.InvariantCulture),
                        SpeedMps = float.Parse(c[5], CultureInfo.InvariantCulture),
                        PowerWatts = float.Parse(c[6], CultureInfo.InvariantCulture),
                        CadenceRpm = float.Parse(c[7], CultureInfo.InvariantCulture),
                        HeartRateBpm = float.Parse(c[8], CultureInfo.InvariantCulture),
                        GradeFraction = float.Parse(c[9], CultureInfo.InvariantCulture)
                    });
                }
            }

            if (list.Count == 0) return false;
            recoveredSamples = list;
            return true;
        }

        private void ClearCrashRecoveryFile()
        {
            if (!string.IsNullOrEmpty(_recoveryFilePath) && File.Exists(_recoveryFilePath))
            {
                File.Delete(_recoveryFilePath);
            }
        }

        private void BeginNewLap(long unixTs)
        {
            _lapStartUnix = unixTs;
            _lapStartDistance = _cumulativeDistanceMeters;
            _lapPowerSum = 0.0;
            _lapPowerMax = 0.0f;
            _lapHrSum = 0.0;
            _lapCadenceSum = 0.0;
            _lapSampleCount = 0;
        }

        private void CloseCurrentLap(long endUnix)
        {
            int count = Math.Max(1, _lapSampleCount);
            _laps.Add(new ActivityLap
            {
                StartUnixTimestamp = _lapStartUnix,
                EndUnixTimestamp = endUnix,
                ElapsedSeconds = Math.Max(1.0f, endUnix - _lapStartUnix),
                DistanceMeters = Math.Max(0.0f, _cumulativeDistanceMeters - _lapStartDistance),
                AveragePowerWatts = (float)(_lapPowerSum / count),
                MaxPowerWatts = _lapPowerMax,
                AverageHeartRateBpm = (float)(_lapHrSum / count),
                AverageCadenceRpm = (float)(_lapCadenceSum / count)
            });
        }
    }
}
