using System;
using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using Velo.Core.Data;
using Velo.Network.Interpolation;
using Velo.Network.Protocol;
using Velo.Network.Reconciliation;
using Velo.Network.Transport;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Velo.Tests.EditMode
{
    public sealed class MultiplayerProtocolAndInterpolationTests
    {
        [Test]
        public void BinaryProtocolV1_MatchesRustByteLayout_AndRoundtripsZeroGc()
        {
            ClientInputTickPacket tick = new ClientInputTickPacket
            {
                RiderId = 42,
                ClientTimeMs = 123_456,
                PowerWatts = 315,
                CadenceRpm = 92,
                HeartRateBpm = 164,
                RiderFlags = 0x05,
                PredictedSCentimeters = 1_234_567,
                PredictedDMillimeters = -1250
            };

            byte[] wire = new byte[64];
            Assert.IsTrue(VeloProtocolV1.TryEncodeClientInputTick(77, in tick, wire, out int written));
            Assert.AreEqual(34, written, "ClientInputTick must be exactly 34 bytes (< 48 B budget).");
            Assert.AreEqual((byte)'V', wire[0]);
            Assert.AreEqual((byte)'L', wire[1]);
            Assert.AreEqual(1, wire[2]);
            Assert.AreEqual((byte)PacketType.ClientInputTick, wire[4]);

            Assert.IsTrue(VeloProtocolV1.TryDecodeHeader(wire.AsSpan(0, written), out PacketHeader hdr));
            Assert.AreEqual(77u, hdr.Seq);
            Assert.IsTrue(VeloProtocolV1.TryDecodeClientInputTick(wire.AsSpan(VeloProtocolV1.PacketHeaderLen), out ClientInputTickPacket decoded));
            Assert.AreEqual(tick.RiderId, decoded.RiderId);
            Assert.AreEqual(tick.PowerWatts, decoded.PowerWatts);
            Assert.AreEqual(tick.PredictedDMillimeters, decoded.PredictedDMillimeters);

            // 100-neighbor WorldSnapshot must be 1643 B (< 2 KB) and decode with 0 B GC Alloc
            CompactRiderState local = CompactRiderState.FromMetric(1, 4321.55, -0.75f, 11.42f, 285, 90, 0x08);
            CompactRiderState[] neighbors = new CompactRiderState[VeloProtocolV1.MaxNeighborsPerSnapshot];
            for (int i = 0; i < neighbors.Length; i++)
            {
                neighbors[i] = CompactRiderState.FromMetric((uint)(i + 2), 4300.0 + i * 0.5, 0.25f, 11.2f, 260, 88, 0x08);
            }

            byte[] snapWire = new byte[VeloProtocolV1.MaxSnapshotPacketLen];
            Assert.IsTrue(VeloProtocolV1.TryEncodeWorldSnapshot(99, 512, 88, 987654321UL, in local, neighbors, snapWire, out int snapLen));
            Assert.AreEqual(1643, snapLen);

            WorldSnapshotBuffer decodedBuf = new WorldSnapshotBuffer();
            bool decodedOk = false;
            TestDelegate decodeAction = () =>
            {
                decodedOk = VeloProtocolV1.TryDecodeWorldSnapshot(snapWire.AsSpan(0, snapLen), 1.0, decodedBuf);
            };
            decodeAction(); // warmup JIT
            Assert.That(decodeAction, Is.Not.AllocatingGCMemory());
            Assert.IsTrue(decodedOk);
            Assert.AreEqual(100, decodedBuf.NeighborCount);
            Assert.AreEqual(88u, decodedBuf.AckSeq);
            Assert.AreEqual(neighbors[99].RiderId, decodedBuf.Neighbors[99].RiderId);
        }

        [Test]
        public void LocalRiderReconciler_FollowsThreeErrorBands()
        {
            LocalRiderReconciler reconciler = default;
            double trackLen = 10000.0;

            // Band 1: |delta| < 0.2 m -> ignored
            double localS = 100.10;
            ReconciliationAction a1 = reconciler.OnAuthoritativeSnapshot(ref localS, 100.0, 0.0, 0.0, trackLen);
            Assert.AreEqual(ReconciliationAction.Ignored, a1);
            Assert.AreEqual(100.10, localS, 1e-6);

            // Band 2: 0.2 m <= |delta| <= 5.0 m -> smooth exponential convergence over 0.5 s
            localS = 100.0;
            ReconciliationAction a2 = reconciler.OnAuthoritativeSnapshot(ref localS, 102.0, 0.0, 0.0, trackLen);
            Assert.AreEqual(ReconciliationAction.SmoothConverge, a2);
            Assert.AreEqual(100.0, localS, 1e-6, "Smooth mode must not teleport on the first frame.");
            for (int f = 0; f < 30; f++) // 0.5 s at 60 Hz
            {
                reconciler.ApplyFrameCorrection(ref localS, 1.0 / 60.0, trackLen);
            }
            Assert.AreEqual(102.0, localS, 0.15, "Must converge smoothly toward authoritative S within 0.5 s.");

            // Band 3: |delta| > 5.0 m -> direct resync
            localS = 100.0;
            ReconciliationAction a3 = reconciler.OnAuthoritativeSnapshot(ref localS, 140.0, 0.0, 0.0, trackLen);
            Assert.AreEqual(ReconciliationAction.DirectResync, a3);
            Assert.AreEqual(140.0, localS, 1e-6);
        }

        [Test]
        public void HermiteInterpolation_IsC1Smooth_Under100msRtt30msJitter3PctLoss_AndZeroGc()
        {
            const int neighborCount = 80;
            const double trackLen = 10000.0;

            SimulatedNetworkTransport transport = new SimulatedNetworkTransport(
                localRiderId: 1,
                neighborCount: neighborCount,
                trackLengthMeters: trackLen,
                impairment: NetworkImpairmentProfile.Degraded100ms3PctLoss);

            using (MultiplayerWorldView worldView = new MultiplayerWorldView(1, trackLen, 100))
            {
                const double dt = 1.0 / 60.0;
                double prevTrackedS = -1.0;
                double maxFrameStepMeters = 0.0;
                int backwardGlitches = 0;

                // Run 4 seconds (240 frames) at 60 Hz under 100 ms RTT + 30 ms jitter + 3 % loss
                for (int frame = 0; frame < 240; frame++)
                {
                    transport.StepSimulation(dt);
                    worldView.UpdateFrame(transport, dt);

                    // After 0.6 s jitter buffer warmup, inspect neighbor #2 continuity
                    if (frame >= 40 && worldView.TryGetInterpolatedRemoteState(2u, out RiderSimState st, out float alpha))
                    {
                        Assert.Greater(alpha, 0.5f, "Active neighbor must remain visible during mild packet loss.");
                        if (prevTrackedS >= 0.0)
                        {
                            double step = LocalRiderReconciler.SignedCircularDelta(prevTrackedS, st.S, trackLen);
                            if (step < -0.02)
                            {
                                backwardGlitches++;
                            }
                            if (Math.Abs(step) > maxFrameStepMeters)
                            {
                                maxFrameStepMeters = Math.Abs(step);
                            }
                        }
                        prevTrackedS = st.S;
                    }
                }

                Assert.AreEqual(neighborCount, worldView.ActiveRemoteCount, "All 80 AoI neighbors must be tracked.");
                Assert.AreEqual(0, backwardGlitches, "Hermite interpolation must never jitter backwards.");
                Assert.Less(maxFrameStepMeters, 0.45, "Per-frame motion at 60 Hz (~10.5 m/s => 0.175 m/f) must stay C1 smooth without snaps.");

                // Verify strict 0 B GC Alloc during steady-state 60 Hz frame updates
                TestDelegate steadyFrame = () =>
                {
                    transport.StepSimulation(dt);
                    worldView.UpdateFrame(transport, dt);
                };
                steadyFrame();
                Assert.That(steadyFrame, Is.Not.AllocatingGCMemory());
            }
        }

        [Test]
        public void HermiteExtrapolation_FadesOutAndEvictsDisconnectedRiderCleanly()
        {
            const double trackLen = 10000.0;
            using (MultiplayerWorldView worldView = new MultiplayerWorldView(1, trackLen, 100))
            {
                WorldSnapshotBuffer snap = new WorldSnapshotBuffer
                {
                    Seq = 1,
                    ServerTick = 1,
                    AckSeq = 1,
                    ServerTimeMs = 1000,
                    LocalReceiveTimeSec = 1.0,
                    LocalState = CompactRiderState.FromMetric(1, 50.0, 0.0f, 10.0f, 250, 90, 0),
                    NeighborCount = 1
                };
                snap.Neighbors[0] = CompactRiderState.FromMetric(99, 60.0, 0.5f, 10.0f, 250, 90, 0);
                worldView.IngestSnapshot(snap, 0.05);

                snap.Seq = 2;
                snap.ServerTick = 2;
                snap.ServerTimeMs = 1200;
                snap.LocalReceiveTimeSec = 1.2;
                snap.Neighbors[0] = CompactRiderState.FromMetric(99, 62.0, 0.5f, 10.0f, 250, 90, 0);
                worldView.UpdateFrame(null, 0.2);
                worldView.IngestSnapshot(snap, 0.05);
                worldView.UpdateFrame(null, 0.016);

                Assert.IsTrue(worldView.TryGetInterpolatedRemoteState(99, out _, out float initialAlpha));
                Assert.AreEqual(1.0f, initialAlpha, 1e-3f);

                // Advance 0.9 s without snapshots -> bounded extrapolation ends, fade alpha drops < 1
                for (int i = 0; i < 54; i++)
                {
                    worldView.UpdateFrame(null, 1.0 / 60.0);
                }
                Assert.IsTrue(worldView.TryGetInterpolatedRemoteState(99, out _, out float fadingAlpha));
                Assert.Less(fadingAlpha, 1.0f, "Prolonged packet loss must trigger clean fade-out.");

                // Advance another 1.0 s -> evicted cleanly from AoI
                for (int i = 0; i < 60; i++)
                {
                    worldView.UpdateFrame(null, 1.0 / 60.0);
                }
                Assert.AreEqual(0, worldView.ActiveRemoteCount, "Disconnected rider must be evicted after timeout.");
            }
        }
    }
}
