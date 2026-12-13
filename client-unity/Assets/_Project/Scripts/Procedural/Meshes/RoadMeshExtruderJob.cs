using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;
using Velo.Procedural.Spline;

namespace Velo.Procedural.Meshes
{
    public sealed class GeneratedRoadChunk
    {
        public int ChunkIndex;
        public AssetId SurfaceAssetId;
        public Mesh Mesh;
        public Bounds WorldBounds;
    }

    /// <summary>
    /// Burst job generating a 6-vertex grounded cambered cross-section per spline sample
    /// (left embankment skirt, left shoulder, left crown, right crown, right shoulder, right embankment skirt)
    /// so mountain roads sit solidly anchored into steep slopes without ever floating.
    /// </summary>
    [BurstCompile]
    public struct RoadChunkExtrusionJob : IJobParallelFor
    {
        public int StartSampleIndex;
        public float ShoulderWidthMeters;
        public float ShoulderDropMeters;
        public float CrownHeightMeters;
        public float EmbankmentSkirtDepthMeters;
        public float UvTileLengthMeters;

        [ReadOnly] public NativeArray<SplineSamplePoint>.ReadOnly Samples;
        [NativeDisableParallelForRestriction] public NativeArray<float3> Vertices;
        [NativeDisableParallelForRestriction] public NativeArray<float3> Normals;
        [NativeDisableParallelForRestriction] public NativeArray<float2> Uvs;

        public void Execute(int localIdx)
        {
            SplineSamplePoint sp = Samples[StartSampleIndex + localIdx];
            float halfW = sp.RoadWidthMeters * 0.5f;
            float outerW = halfW + ShoulderWidthMeters;
            float skirtOuterW = outerW + 0.65f;
            float3 center = sp.Position + new float3(0f, 0.02f, 0f);
            float3 right = sp.Right;
            float3 up = sp.Up;
            float vCoord = (float)(sp.S / UvTileLengthMeters);

            int baseV = localIdx * 6;
            Vertices[baseV + 0] = center - right * skirtOuterW - new float3(0f, EmbankmentSkirtDepthMeters, 0f);
            Vertices[baseV + 1] = center - right * outerW - up * ShoulderDropMeters;
            Vertices[baseV + 2] = center - right * halfW + up * CrownHeightMeters;
            Vertices[baseV + 3] = center + right * halfW + up * CrownHeightMeters;
            Vertices[baseV + 4] = center + right * outerW - up * ShoulderDropMeters;
            Vertices[baseV + 5] = center + right * skirtOuterW - new float3(0f, EmbankmentSkirtDepthMeters, 0f);

            float3 leftBankNorm = math.normalizesafe(-right * 0.75f + up * 0.65f, up);
            float3 rightBankNorm = math.normalizesafe(right * 0.75f + up * 0.65f, up);
            Normals[baseV + 0] = leftBankNorm;
            Normals[baseV + 1] = up;
            Normals[baseV + 2] = up;
            Normals[baseV + 3] = up;
            Normals[baseV + 4] = up;
            Normals[baseV + 5] = rightBankNorm;

            Uvs[baseV + 0] = new float2(-0.35f, vCoord);
            Uvs[baseV + 1] = new float2(-0.15f, vCoord);
            Uvs[baseV + 2] = new float2(0.0f, vCoord);
            Uvs[baseV + 3] = new float2(1.0f, vCoord);
            Uvs[baseV + 4] = new float2(1.15f, vCoord);
            Uvs[baseV + 5] = new float2(1.35f, vCoord);
        }
    }

    /// <summary>
    /// Extrudes 250 m road chunks along RoadSpline3D split cleanly at surface/bridge/tunnel transitions.
    /// References only logical AssetId (never concrete Unity materials).
    /// </summary>
    public static class RoadMeshExtruder
    {
        public const float DefaultChunkLengthMeters = 250.0f;

        public static List<GeneratedRoadChunk> ExtrudeAllChunks(
            RoadSpline3D spline,
            float chunkLengthMeters = DefaultChunkLengthMeters,
            bool isCesiumHybridMode = false)
        {
            List<GeneratedRoadChunk> chunks = new List<GeneratedRoadChunk>();
            int totalSamples = spline != null ? spline.SampleCount : 0;
            if (totalSamples < 2) return chunks;

            NativeArray<SplineSamplePoint>.ReadOnly samples = spline.Samples;
            int chunkIdx = 0;
            int startIdx = 0;

            while (startIdx < totalSamples - 1)
            {
                AssetId chunkAssetId = ResolveSampleAssetId(samples[startIdx]);
                double chunkStartS = samples[startIdx].S;
                int endIdx = startIdx + 1;

                while (endIdx < totalSamples - 1)
                {
                    if (samples[endIdx].S - chunkStartS >= chunkLengthMeters)
                    {
                        break;
                    }
                    if (ResolveSampleAssetId(samples[endIdx]) != chunkAssetId)
                    {
                        break;
                    }
                    endIdx++;
                }

                int count = endIdx - startIdx + 1;
                Mesh mesh = BuildChunkMesh(samples, startIdx, count, chunkIdx, isCesiumHybridMode);
                chunks.Add(new GeneratedRoadChunk
                {
                    ChunkIndex = chunkIdx,
                    SurfaceAssetId = chunkAssetId,
                    Mesh = mesh,
                    WorldBounds = mesh.bounds
                });

                chunkIdx++;
                startIdx = endIdx;
            }

            return chunks;
        }

        private static Mesh BuildChunkMesh(
            NativeArray<SplineSamplePoint>.ReadOnly samples,
            int startSampleIndex,
            int sampleCount,
            int chunkIndex,
            bool isCesiumHybridMode)
        {
            const int vertsPerRow = 6;
            const int stripsPerRow = vertsPerRow - 1;
            int vertCount = sampleCount * vertsPerRow;
            int quadRows = sampleCount - 1;
            int triCount = quadRows * stripsPerRow * 6; // 5 strips across width * 6 indices

            NativeArray<float3> verts = new NativeArray<float3>(vertCount, Allocator.TempJob);
            NativeArray<float3> norms = new NativeArray<float3>(vertCount, Allocator.TempJob);
            NativeArray<float2> uvs = new NativeArray<float2>(vertCount, Allocator.TempJob);

            try
            {
                // In Cesium Google 3D Hybrid mode, extend the sloped gravel/grass shoulder to 1.85 m + deep skirt (-2.4 m)
                // so the procedural PBR road blends cleanly into the Google 3D Tiles corridor cutout!
                RoadChunkExtrusionJob job = new RoadChunkExtrusionJob
                {
                    StartSampleIndex = startSampleIndex,
                    ShoulderWidthMeters = isCesiumHybridMode ? 1.85f : 0.85f,
                    ShoulderDropMeters = isCesiumHybridMode ? 0.24f : 0.08f,
                    CrownHeightMeters = 0.03f,
                    EmbankmentSkirtDepthMeters = isCesiumHybridMode ? 2.40f : 1.65f,
                    UvTileLengthMeters = 8.0f,
                    Samples = samples,
                    Vertices = verts,
                    Normals = norms,
                    Uvs = uvs
                };
                job.Schedule(sampleCount, 32).Complete();

                Vector3[] vArr = new Vector3[vertCount];
                Vector3[] nArr = new Vector3[vertCount];
                Vector2[] uvArr = new Vector2[vertCount];
                for (int i = 0; i < vertCount; i++)
                {
                    vArr[i] = verts[i];
                    nArr[i] = norms[i];
                    uvArr[i] = uvs[i];
                }

                int[] roadTris = new int[quadRows * 6];
                int[] shoulderTris = new int[quadRows * (stripsPerRow - 1) * 6];
                int tRoad = 0;
                int tShoulder = 0;
                for (int r = 0; r < quadRows; r++)
                {
                    int row0 = r * vertsPerRow;
                    int row1 = (r + 1) * vertsPerRow;
                    for (int strip = 0; strip < stripsPerRow; strip++)
                    {
                        int a = row0 + strip;
                        int b = row0 + strip + 1;
                        int c = row1 + strip;
                        int d = row1 + strip + 1;

                        if (strip == 2)
                        {
                            // Submesh 0: Main road carriageway (u = 0..1, clean single white lines + centerline)
                            roadTris[tRoad++] = a;
                            roadTris[tRoad++] = c;
                            roadTris[tRoad++] = b;
                            roadTris[tRoad++] = b;
                            roadTris[tRoad++] = c;
                            roadTris[tRoad++] = d;
                        }
                        else
                        {
                            // Submesh 1: Sloped gravel/verge shoulder + embankment skirt (never repeats road lines!)
                            shoulderTris[tShoulder++] = a;
                            shoulderTris[tShoulder++] = c;
                            shoulderTris[tShoulder++] = b;
                            shoulderTris[tShoulder++] = b;
                            shoulderTris[tShoulder++] = c;
                            shoulderTris[tShoulder++] = d;
                        }
                    }
                }

                Mesh mesh = new Mesh { name = $"RoadChunk_{chunkIndex}" };
                if (vertCount > 65535)
                {
                    mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                }
                mesh.vertices = vArr;
                mesh.normals = nArr;
                mesh.uv = uvArr;
                mesh.subMeshCount = 2;
                mesh.SetTriangles(roadTris, 0);
                mesh.SetTriangles(shoulderTris, 1);
                mesh.RecalculateBounds();
                return mesh;
            }
            finally
            {
                verts.Dispose();
                norms.Dispose();
                uvs.Dispose();
            }
        }

        private static AssetId ResolveSampleAssetId(in SplineSamplePoint sp)
        {
            if (sp.IsTunnel != 0) return AssetId.Road_Tunnel;
            if (sp.IsBridge != 0) return AssetId.Road_Bridge;
            switch (sp.Surface)
            {
                case RoadSurfaceType.Cobblestone: return AssetId.Road_Cobblestone;
                case RoadSurfaceType.Gravel:
                case RoadSurfaceType.Dirt:
                    return AssetId.Road_Gravel;
                default:
                    return AssetId.Road_Asphalt;
            }
        }
    }
}
