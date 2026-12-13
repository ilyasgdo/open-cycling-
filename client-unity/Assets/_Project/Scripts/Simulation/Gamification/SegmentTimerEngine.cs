using System;
using Unity.Mathematics;
using Velo.Core.Data.Gamification;

namespace Velo.Core.Simulation.Gamification
{
    /// <summary>
    /// Zero-GC client-side timed segment engine matching Rust `velo-server/src/segments.rs`.
    /// Performs sub-frame linear crossing interpolation (< 0.005 s precision), live split timing,
    /// sliding 60-minute session leaderboards, PR tracking, and distinctive jersey awards.
    /// </summary>
    public sealed class SegmentTimerEngine
    {
        public const int MaxSegments = 16;
        public const int MaxLeaderboardEntries = 64;
        public const double SessionWindowSeconds = 3600.0;

        private struct ActiveAttempt
        {
            public bool Active;
            public double StartTimeSec;
            public double PowerSum;
            public int Samples;
        }

        private readonly SegmentDefinition[] _segments = new SegmentDefinition[MaxSegments];
        private readonly ActiveAttempt[] _attempts = new ActiveAttempt[MaxSegments];
        private readonly double[] _personalBests = new double[MaxSegments];
        private readonly double[] _sessionBestTimes = new double[MaxSegments];
        private readonly uint[] _sessionLeaders = new uint[MaxSegments];
        private readonly SegmentEffortRecord[] _leaderboard = new SegmentEffortRecord[MaxLeaderboardEntries];

        private int _segmentCount;
        private int _leaderboardCount;
        private LiveSegmentTimingState _liveState;
        private uint _greenJerseyHolder;
        private uint _polkaJerseyHolder;
        private uint _yellowJerseyHolder;

        public int SegmentCount => _segmentCount;
        public int LeaderboardCount => _leaderboardCount;
        public LiveSegmentTimingState LiveState => _liveState;
        public uint GreenJerseyHolder => _greenJerseyHolder;
        public uint PolkaJerseyHolder => _polkaJerseyHolder;
        public uint YellowJerseyHolder => _yellowJerseyHolder;

        public void ClearSegments()
        {
            _segmentCount = 0;
            _leaderboardCount = 0;
            _liveState = default;
            _greenJerseyHolder = 0;
            _polkaJerseyHolder = 0;
            _yellowJerseyHolder = 0;
        }

        public bool AddSegment(in SegmentDefinition definition)
        {
            if (_segmentCount >= MaxSegments)
            {
                return false;
            }

            int idx = _segmentCount++;
            _segments[idx] = definition;
            _attempts[idx] = default;
            _personalBests[idx] = 0.0;
            _sessionBestTimes[idx] = 0.0;
            _sessionLeaders[idx] = 0;
            return true;
        }

        public SegmentDefinition GetSegment(int index) => _segments[index];

        public double GetPersonalBestSeconds(uint segmentId)
        {
            for (int i = 0; i < _segmentCount; i++)
            {
                if (_segments[i].Id == segmentId)
                {
                    return _personalBests[i];
                }
            }
            return 0.0;
        }

        public JerseyKind GetRiderJersey(uint riderId)
        {
            if (riderId == 0) return JerseyKind.None;
            if (_yellowJerseyHolder == riderId) return JerseyKind.YellowLap;
            if (_polkaJerseyHolder == riderId) return JerseyKind.PolkaDotKom;
            if (_greenJerseyHolder == riderId) return JerseyKind.GreenSprint;
            return JerseyKind.None;
        }

        /// <summary>
        /// Evaluates segment arch crossings for a rider over `[prevTimeSec, currTimeSec]`.
        /// Returns true and populates `completedEffort` if a segment finished on this tick.
        /// Guaranteed 0 B GC Alloc.
        /// </summary>
        public bool UpdateRider(
            uint riderId,
            bool isLocalRider,
            double prevS,
            double currS,
            double prevTimeSec,
            double currTimeSec,
            float powerWatts,
            double trackLengthMeters,
            out SegmentEffortRecord completedEffort)
        {
            completedEffort = default;
            bool finishedAny = false;
            double dt = math.max(1e-6, currTimeSec - prevTimeSec);

            for (int i = 0; i < _segmentCount; i++)
            {
                SegmentDefinition seg = _segments[i];

                if (TryCrossArchFraction(prevS, currS, seg.StartS, trackLengthMeters, out double startFrac))
                {
                    if (isLocalRider)
                    {
                        _attempts[i] = new ActiveAttempt
                        {
                            Active = true,
                            StartTimeSec = prevTimeSec + startFrac * dt,
                            PowerSum = powerWatts,
                            Samples = 1
                        };
                    }
                    continue;
                }

                if (isLocalRider && _attempts[i].Active)
                {
                    _attempts[i].PowerSum += powerWatts;
                    _attempts[i].Samples++;

                    if (TryCrossArchFraction(prevS, currS, seg.EndS, trackLengthMeters, out double endFrac))
                    {
                        double finishTime = prevTimeSec + endFrac * dt;
                        double elapsed = math.max(0.01, finishTime - _attempts[i].StartTimeSec);
                        ushort avgPower = (ushort)math.clamp(math.round(_attempts[i].PowerSum / math.max(1, _attempts[i].Samples)), 0.0, 65535.0);
                        _attempts[i].Active = false;

                        completedEffort = new SegmentEffortRecord
                        {
                            RiderId = riderId,
                            SegmentId = seg.Id,
                            ElapsedSeconds = elapsed,
                            AvgPowerWatts = avgPower,
                            CompletedAtSec = finishTime
                        };

                        RecordEffort(i, in completedEffort, isLocalRider);
                        finishedAny = true;
                    }
                }
            }

            if (isLocalRider)
            {
                RefreshLiveState(currTimeSec);
            }

            return finishedAny;
        }

        /// <summary>
        /// Ingests an authoritative remote/server segment finish into the session leaderboard & jerseys.
        /// Guaranteed 0 B GC Alloc.
        /// </summary>
        public void IngestCompletedEffort(in SegmentEffortRecord effort, bool isLocalRider)
        {
            for (int i = 0; i < _segmentCount; i++)
            {
                if (_segments[i].Id == effort.SegmentId)
                {
                    RecordEffort(i, in effort, isLocalRider);
                    return;
                }
            }
        }

        private void RecordEffort(int segIdx, in SegmentEffortRecord effort, bool isLocalRider)
        {
            if (isLocalRider && (_personalBests[segIdx] <= 0.0 || effort.ElapsedSeconds < _personalBests[segIdx]))
            {
                _personalBests[segIdx] = effort.ElapsedSeconds;
            }

            // Insert into pre-allocated leaderboard buffer
            if (_leaderboardCount < MaxLeaderboardEntries)
            {
                _leaderboard[_leaderboardCount++] = effort;
            }
            else
            {
                // Replace slowest/oldest slot
                int worstIdx = 0;
                for (int k = 1; k < _leaderboardCount; k++)
                {
                    if (_leaderboard[k].ElapsedSeconds > _leaderboard[worstIdx].ElapsedSeconds)
                    {
                        worstIdx = k;
                    }
                }
                if (effort.ElapsedSeconds < _leaderboard[worstIdx].ElapsedSeconds)
                {
                    _leaderboard[worstIdx] = effort;
                }
            }

            // Evict efforts older than 60 minutes and determine current session leader for this segment
            double cutoff = effort.CompletedAtSec - SessionWindowSeconds;
            double bestTime = double.MaxValue;
            uint bestRider = 0;
            int write = 0;
            for (int k = 0; k < _leaderboardCount; k++)
            {
                SegmentEffortRecord rec = _leaderboard[k];
                if (rec.CompletedAtSec < cutoff)
                {
                    continue;
                }
                _leaderboard[write++] = rec;
                if (rec.SegmentId == _segments[segIdx].Id && rec.ElapsedSeconds < bestTime)
                {
                    bestTime = rec.ElapsedSeconds;
                    bestRider = rec.RiderId;
                }
            }
            _leaderboardCount = write;

            if (bestRider != 0)
            {
                _sessionBestTimes[segIdx] = bestTime;
                _sessionLeaders[segIdx] = bestRider;
                switch (_segments[segIdx].Type)
                {
                    case SegmentType.Sprint:
                        _greenJerseyHolder = bestRider;
                        break;
                    case SegmentType.KOM_QOM:
                        _polkaJerseyHolder = bestRider;
                        break;
                    default:
                        _yellowJerseyHolder = bestRider;
                        break;
                }
            }
        }

        private void RefreshLiveState(double currTimeSec)
        {
            for (int i = 0; i < _segmentCount; i++)
            {
                if (_attempts[i].Active)
                {
                    _liveState = new LiveSegmentTimingState
                    {
                        IsActive = true,
                        SegmentId = _segments[i].Id,
                        Type = _segments[i].Type,
                        ElapsedSeconds = math.max(0.0, currTimeSec - _attempts[i].StartTimeSec),
                        PersonalBestSeconds = _personalBests[i],
                        LeaderSeconds = _sessionBestTimes[i]
                    };
                    return;
                }
            }

            _liveState = default;
        }

        public static bool TryCrossArchFraction(double prevS, double currS, double archS, double trackLength, out double fraction)
        {
            fraction = 0.0;
            double ds = currS - prevS;
            if (trackLength > 0.0 && ds < -trackLength * 0.5)
            {
                ds += trackLength;
            }
            if (ds <= 1e-6 || ds > 100.0)
            {
                return false;
            }

            double dArch = archS - prevS;
            if (trackLength > 0.0)
            {
                if (dArch < -trackLength * 0.5) dArch += trackLength;
                else if (dArch > trackLength * 0.5) dArch -= trackLength;
            }

            if (dArch >= 0.0 && dArch <= ds)
            {
                fraction = math.clamp(dArch / ds, 0.0, 1.0);
                return true;
            }

            return false;
        }
    }
}
