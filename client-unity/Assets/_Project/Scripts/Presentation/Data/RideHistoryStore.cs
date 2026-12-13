using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using Velo.Core.Data.Analytics;

namespace Velo.Presentation.Data
{
    [Serializable]
    public sealed class RideSummaryRecord
    {
        public string IsoDate = string.Empty;
        public long TimestampUnix;
        public string RouteName = string.Empty;
        public int DurationSeconds;
        public float DistanceKm;
        public float ElevationGainMeters;
        public float AvgSpeedKmh;
        public float MaxSpeedKmh;
        public float AvgPowerWatts;
        public float MaxPowerWatts;
        public float NormalizedPowerWatts;
        public float IntensityFactor;
        public float Tss;
        public float TotalWorkKj;
        public float AvgHeartRateBpm;
        public float Best5sWatts;
        public float Best15sWatts;
        public float Best1mWatts;
        public float Best5mWatts;
        public float Best20mWatts;
        public float Best60mWatts;
        public string FitFilePath = string.Empty;
    }

    [Serializable]
    public sealed class RideHistorySnapshot
    {
        public int SchemaVersion = 1;
        public List<RideSummaryRecord> Rides = new List<RideSummaryRecord>();
    }

    /// <summary>
    /// Persists completed ride summaries locally (`velo_ride_history.json`) and computes
    /// the 90-day Performance Management Chart (CTL Fitness / ATL Fatigue / TSB Form).
    /// </summary>
    public sealed class RideHistoryStore
    {
        private readonly string _filePath;
        private RideHistorySnapshot _snapshot = new RideHistorySnapshot();

        public IReadOnlyList<RideSummaryRecord> Rides => _snapshot.Rides;
        public string FilePath => _filePath;

        public RideHistoryStore(string filePath)
        {
            _filePath = filePath;
            Load();
        }

        public void Load()
        {
            if (string.IsNullOrEmpty(_filePath) || !File.Exists(_filePath))
            {
                _snapshot = new RideHistorySnapshot();
                return;
            }

            try
            {
                string json = File.ReadAllText(_filePath);
                RideHistorySnapshot loaded = JsonUtility.FromJson<RideHistorySnapshot>(json);
                if (loaded != null && loaded.Rides != null)
                {
                    _snapshot = loaded;
                }
                else
                {
                    _snapshot = new RideHistorySnapshot();
                }
            }
            catch (Exception)
            {
                _snapshot = new RideHistorySnapshot();
            }
        }

        public void AddRide(RideSummaryRecord record)
        {
            if (record == null) return;
            _snapshot.Rides.Add(record);
            Save();
        }

        public void Save()
        {
            if (string.IsNullOrEmpty(_filePath)) return;
            string dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonUtility.ToJson(_snapshot, prettyPrint: true));
            if (File.Exists(_filePath))
            {
                File.Delete(_filePath);
            }
            File.Move(tmp, _filePath);
        }

        /// <summary>
        /// Aggregates daily TSS over the past `days` (default 90) ending on `todayUtc`
        /// and evaluates the Coggan PMC curve (CTL 42d / ATL 7d / TSB).
        /// </summary>
        public List<FitnessCurvePoint> BuildPmcCurve(DateTime todayUtc, int days = 90)
        {
            int count = Math.Clamp(days, 7, 365);
            DateTime endDate = todayUtc.Date;
            DateTime startDate = endDate.AddDays(-(count - 1));
            float[] dailyTss = new float[count];

            for (int i = 0; i < _snapshot.Rides.Count; i++)
            {
                RideSummaryRecord r = _snapshot.Rides[i];
                if (r == null || r.Tss <= 0.0f) continue;

                DateTime rideDate;
                if (!string.IsNullOrEmpty(r.IsoDate)
                    && DateTime.TryParseExact(r.IsoDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
                {
                    rideDate = parsed.Date;
                }
                else if (r.TimestampUnix > 0)
                {
                    rideDate = DateTimeOffset.FromUnixTimeSeconds(r.TimestampUnix).UtcDateTime.Date;
                }
                else
                {
                    continue;
                }

                int dayIdx = (int)(rideDate - startDate).TotalDays;
                if (dayIdx >= 0 && dayIdx < count)
                {
                    dailyTss[dayIdx] += r.Tss;
                }
            }

            return TrainingMetricsCalculator.ComputeFitnessCurve(dailyTss);
        }
    }
}
