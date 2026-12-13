using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using Velo.Core.Data;
using Velo.Presentation.Assets;

namespace Velo.Presentation.Instancing
{
    public struct TileBoundsData
    {
        public float3 Center;
        public float3 Extents;
    }

    [BurstCompile]
    public struct FrustumCullTilesJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<float4> FrustumPlanes; // 6 planes: (normal.xyz, distance)
        [ReadOnly] public NativeArray<TileBoundsData> TileBounds;
        [WriteOnly] public NativeArray<byte> VisibilityFlags;

        public void Execute(int index)
        {
            TileBoundsData bounds = TileBounds[index];
            for (int p = 0; p < 6; p++)
            {
                float4 plane = FrustumPlanes[p];
                float3 normal = plane.xyz;
                float r = math.dot(bounds.Extents, math.abs(normal));
                float s = math.dot(normal, bounds.Center) + plane.w;
                if (s + r < 0.0f)
                {
                    VisibilityFlags[index] = 0;
                    return;
                }
            }

            VisibilityFlags[index] = 1;
        }
    }

    /// <summary>
    /// High-throughput GPU Instancing batcher using Graphics.RenderMeshInstanced.
    /// Groups props by (AssetId, TileId), runs Burst CPU frustum culling per tile,
    /// and renders thousands of props with 0 B GC Alloc per frame.
    /// </summary>
    public sealed class InstancedPropBatcher : IDisposable
    {
        private const int MaxInstancesPerDrawCall = 1023;

        private sealed class PropTileBatch
        {
            public AssetId AssetId;
            public int TileId;
            public TileBoundsData Bounds;
            public Matrix4x4[] Matrices;
            public int InstanceCount;
            public int CachedVariantCount;
            public Matrix4x4[][] VariantMatrices;
            public int[] VariantCounts;
        }

        private readonly List<PropTileBatch> _batches = new List<PropTileBatch>(128);
        private readonly Plane[] _unityPlanesScratch = new Plane[6];
        private NativeArray<float4> _frustumPlanesNative;
        private NativeArray<TileBoundsData> _tileBoundsNative;
        private NativeArray<byte> _visibilityFlagsNative;
        private ThemeCatalogSO _preparedVariantTheme;
        private bool _boundsBufferDirty;
        private bool _disposed;

        public int TotalBatchCount => _batches.Count;
        public int TotalInstanceCount { get; private set; }
        public int LastSubmittedDrawCalls { get; private set; }
        public int LastVisibleInstances { get; private set; }

        public InstancedPropBatcher()
        {
            _frustumPlanesNative = new NativeArray<float4>(6, Allocator.Persistent);
        }

        /// <summary>
        /// Registers a tile batch of transforms for a given logical AssetId.
        /// Called at world/tile load time, never per-frame.
        /// </summary>
        public void AddTileBatch(AssetId assetId, int tileId, Matrix4x4[] matrices, int count, Bounds worldBounds)
        {
            ThrowIfDisposed();

            if (matrices == null || count <= 0)
            {
                return;
            }

            int clampedCount = count <= matrices.Length ? count : matrices.Length;
            PropTileBatch batch = new PropTileBatch
            {
                AssetId = assetId,
                TileId = tileId,
                Bounds = new TileBoundsData
                {
                    Center = worldBounds.center,
                    Extents = worldBounds.extents
                },
                Matrices = matrices,
                InstanceCount = clampedCount
            };

            _batches.Add(batch);
            TotalInstanceCount += clampedCount;
            _boundsBufferDirty = true;
        }

        public void Clear()
        {
            _batches.Clear();
            TotalInstanceCount = 0;
            LastSubmittedDrawCalls = 0;
            LastVisibleInstances = 0;
            _preparedVariantTheme = null;
            _boundsBufferDirty = true;
        }

        /// <summary>
        /// Culls tiles with Burst and submits visible instances via Graphics.RenderMeshInstanced.
        /// Guaranteed 0 B GC Alloc per frame once tile buffers are built.
        /// </summary>
        public void Render(Camera camera, IAssetCatalog catalog)
        {
            ThrowIfDisposed();

            int batchCount = _batches.Count;
            if (batchCount == 0 || camera == null || catalog == null || !catalog.IsThemeLoaded)
            {
                LastSubmittedDrawCalls = 0;
                LastVisibleInstances = 0;
                return;
            }

            EnsureNativeCullBuffers(batchCount);

            // Pre-split all multi-variant batches once per theme change (even off-frustum tiles)
            // so newly visible tiles NEVER allocate memory mid-ride!
            if (_preparedVariantTheme != catalog.ActiveTheme)
            {
                for (int b = 0; b < batchCount; b++)
                {
                    PropTileBatch pb = _batches[b];
                    int vc = catalog.GetInstancedVariantCount(pb.AssetId);
                    if (vc > 1)
                    {
                        EnsureBatchVariantSplit(pb, vc);
                    }
                }
                _preparedVariantTheme = catalog.ActiveTheme;
            }

            GeometryUtility.CalculateFrustumPlanes(camera, _unityPlanesScratch);
            for (int i = 0; i < 6; i++)
            {
                Vector3 n = _unityPlanesScratch[i].normal;
                _frustumPlanesNative[i] = new float4(n.x, n.y, n.z, _unityPlanesScratch[i].distance);
            }

            FrustumCullTilesJob cullJob = new FrustumCullTilesJob
            {
                FrustumPlanes = _frustumPlanesNative,
                TileBounds = _tileBoundsNative,
                VisibilityFlags = _visibilityFlagsNative
            };

            cullJob.Schedule(batchCount, 16).Complete();

            int drawCalls = 0;
            int visibleInstances = 0;

            for (int i = 0; i < batchCount; i++)
            {
                if (_visibilityFlagsNative[i] == 0)
                {
                    continue;
                }

                PropTileBatch batch = _batches[i];
                int variantCount = catalog.GetInstancedVariantCount(batch.AssetId);
                if (variantCount <= 0)
                {
                    continue;
                }

                Bounds batchWorldBounds = new Bounds(batch.Bounds.Center, batch.Bounds.Extents * 2.0f);

                if (variantCount == 1)
                {
                    if (!catalog.TryGetInstancedAsset(batch.AssetId, out InstancedMeshAsset asset))
                    {
                        continue;
                    }

                    drawCalls += SubmitSingleMeshAsset(asset, batch.Matrices, batch.InstanceCount, batchWorldBounds);
                    visibleInstances += batch.InstanceCount;
                }
                else
                {
                    EnsureBatchVariantSplit(batch, variantCount);
                    for (int v = 0; v < variantCount; v++)
                    {
                        int vCount = batch.VariantCounts[v];
                        if (vCount <= 0) continue;
                        if (!catalog.TryGetInstancedVariant(batch.AssetId, v, out InstancedMeshAsset variantAsset))
                        {
                            continue;
                        }

                        drawCalls += SubmitSingleMeshAsset(variantAsset, batch.VariantMatrices[v], vCount, batchWorldBounds);
                        visibleInstances += vCount;
                    }
                }
            }

            LastSubmittedDrawCalls = drawCalls;
            LastVisibleInstances = visibleInstances;
        }

        private static int SubmitSingleMeshAsset(InstancedMeshAsset asset, Matrix4x4[] matrices, int count, Bounds worldBounds)
        {
            int drawCalls = 0;
            int subMeshCount = asset.SubMeshCount;
            if (subMeshCount < 1) subMeshCount = 1;
            ShadowCastingMode shadowMode = asset.CastShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;

            for (int sub = 0; sub < subMeshCount; sub++)
            {
                Material subMat = asset.GetSubMeshMaterial(sub);
                if (subMat == null) continue;

                RenderParams rp = new RenderParams(subMat)
                {
                    shadowCastingMode = shadowMode,
                    receiveShadows = true,
                    worldBounds = worldBounds
                };

                int offset = 0;
                int remaining = count;
                while (remaining > 0)
                {
                    int chunk = remaining > MaxInstancesPerDrawCall ? MaxInstancesPerDrawCall : remaining;
                    Graphics.RenderMeshInstanced(rp, asset.Mesh, sub, matrices, chunk, offset);
                    offset += chunk;
                    remaining -= chunk;
                    drawCalls++;
                }
            }

            return drawCalls;
        }

        /// <summary>
        /// Splits a batch's Matrix4x4[] across K variants deterministically once per theme/world load
        /// (cached on the batch so steady-state Render() remains strictly 0 B GC Alloc per frame).
        /// </summary>
        private static void EnsureBatchVariantSplit(PropTileBatch batch, int variantCount)
        {
            if (batch.CachedVariantCount == variantCount && batch.VariantMatrices != null && batch.VariantCounts != null)
            {
                return;
            }

            int[] counts = new int[variantCount];
            int total = batch.InstanceCount;
            for (int i = 0; i < total; i++)
            {
                // Spatial deterministic hash from world X/Z so neighboring trees/houses alternate organically
                Vector4 pos = batch.Matrices[i].GetColumn(3);
                uint h = (uint)math.abs((int)(pos.x * 13.7f) ^ (int)(pos.z * 29.3f) ^ (i * 7));
                counts[h % (uint)variantCount]++;
            }

            Matrix4x4[][] split = new Matrix4x4[variantCount][];
            int[] cursors = new int[variantCount];
            for (int v = 0; v < variantCount; v++)
            {
                split[v] = counts[v] > 0 ? new Matrix4x4[counts[v]] : Array.Empty<Matrix4x4>();
            }

            for (int i = 0; i < total; i++)
            {
                Vector4 pos = batch.Matrices[i].GetColumn(3);
                uint h = (uint)math.abs((int)(pos.x * 13.7f) ^ (int)(pos.z * 29.3f) ^ (i * 7));
                int v = (int)(h % (uint)variantCount);
                split[v][cursors[v]++] = batch.Matrices[i];
            }

            batch.VariantMatrices = split;
            batch.VariantCounts = counts;
            batch.CachedVariantCount = variantCount;
        }

        private void EnsureNativeCullBuffers(int batchCount)
        {
            if (!_boundsBufferDirty && _tileBoundsNative.IsCreated && _tileBoundsNative.Length == batchCount)
            {
                return;
            }

            if (_tileBoundsNative.IsCreated)
            {
                _tileBoundsNative.Dispose();
            }

            if (_visibilityFlagsNative.IsCreated)
            {
                _visibilityFlagsNative.Dispose();
            }

            _tileBoundsNative = new NativeArray<TileBoundsData>(batchCount, Allocator.Persistent);
            _visibilityFlagsNative = new NativeArray<byte>(batchCount, Allocator.Persistent);

            for (int i = 0; i < batchCount; i++)
            {
                _tileBoundsNative[i] = _batches[i].Bounds;
            }

            _boundsBufferDirty = false;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            if (_frustumPlanesNative.IsCreated)
            {
                _frustumPlanesNative.Dispose();
            }

            if (_tileBoundsNative.IsCreated)
            {
                _tileBoundsNative.Dispose();
            }

            if (_visibilityFlagsNative.IsCreated)
            {
                _visibilityFlagsNative.Dispose();
            }

            _batches.Clear();
            _disposed = true;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(InstancedPropBatcher));
            }
        }
    }
}
