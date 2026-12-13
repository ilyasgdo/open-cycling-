using Unity.Mathematics;
using Velo.Core.Data;

namespace Velo.Procedural
{
    /// <summary>
    /// Track coordinate evaluator shared by Sandbox (Phase 01) and Map-to-3D splines (Phase 04).
    /// Converts pure simulation coordinates (s, d) into 3D world pose without referencing rendering assets.
    /// </summary>
    public interface ITrackEvaluator
    {
        double TrackLengthMeters { get; }
        void EvaluatePose(double s, float lateralOffsetD, out float3 position, out float3 forward, out float3 up);
        RoadSurfaceType SampleSurface(double s);
    }

    /// <summary>
    /// Circular test track evaluator for Phase 01 Sandbox validation.
    /// </summary>
    public sealed class CircularTrackEvaluator : ITrackEvaluator
    {
        private readonly double _radiusMeters;
        private readonly double _circumferenceMeters;

        public double RadiusMeters => _radiusMeters;
        public double TrackLengthMeters => _circumferenceMeters;

        public CircularTrackEvaluator(double radiusMeters = 160.0)
        {
            _radiusMeters = radiusMeters > 10.0 ? radiusMeters : 160.0;
            _circumferenceMeters = 2.0 * math.PI_DBL * _radiusMeters;
        }

        public void EvaluatePose(double s, float lateralOffsetD, out float3 position, out float3 forward, out float3 up)
        {
            double angle = s / _radiusMeters;
            double cosA = math.cos(angle);
            double sinA = math.sin(angle);
            double effectiveRadius = _radiusMeters + lateralOffsetD;

            position = new float3(
                (float)(effectiveRadius * cosA),
                0.0f,
                (float)(effectiveRadius * sinA));

            // Tangent along increasing angle (counter-clockwise on XZ plane)
            forward = new float3((float)(-sinA), 0.0f, (float)cosA);
            up = new float3(0.0f, 1.0f, 0.0f);
        }

        public RoadSurfaceType SampleSurface(double s)
        {
            return RoadSurfaceType.Asphalt;
        }
    }
}
