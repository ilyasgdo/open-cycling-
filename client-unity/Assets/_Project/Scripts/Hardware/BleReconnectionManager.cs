using System;
using Velo.Core.Data;

namespace Velo.Hardware
{
    /// <summary>
    /// Per-slot BLE watchdog &amp; exponential backoff auto-reconnect manager.
    /// Detects micro-dropouts (> 3.0 s packet silence) and reconnects transparently
    /// without terminating the active ride or workout.
    /// </summary>
    public sealed class BleReconnectionManager
    {
        public const float PacketWatchdogTimeoutSeconds = 3.0f;
        public const float InitialBackoffSeconds = 1.0f;
        public const float MaxBackoffSeconds = 10.0f;

        private struct SlotTracker
        {
            public string DeviceId;
            public string DisplayName;
            public SensorConnectionState State;
            public float SilenceTimer;
            public float ReconnectCountdown;
            public float CurrentBackoff;
            public int ReconnectAttempts;
        }

        private readonly SlotTracker[] _slots = new SlotTracker[4];

        public event Action<SensorSlot, string> ReconnectRequested;

        public void RegisterSlot(SensorSlot slot, string deviceId, string displayName)
        {
            int idx = (int)slot;
            _slots[idx] = new SlotTracker
            {
                DeviceId = deviceId,
                DisplayName = displayName,
                State = SensorConnectionState.Connecting,
                SilenceTimer = 0.0f,
                ReconnectCountdown = 0.0f,
                CurrentBackoff = InitialBackoffSeconds,
                ReconnectAttempts = 0
            };
        }

        public void ClearSlot(SensorSlot slot)
        {
            _slots[(int)slot] = default;
        }

        public void NotifyConnected(SensorSlot slot)
        {
            ref SlotTracker tracker = ref _slots[(int)slot];
            if (string.IsNullOrEmpty(tracker.DeviceId)) return;

            tracker.State = SensorConnectionState.Connected;
            tracker.SilenceTimer = 0.0f;
            tracker.ReconnectCountdown = 0.0f;
            tracker.CurrentBackoff = InitialBackoffSeconds;
            tracker.ReconnectAttempts = 0;
        }

        public void NotifyPacketReceived(SensorSlot slot)
        {
            ref SlotTracker tracker = ref _slots[(int)slot];
            if (string.IsNullOrEmpty(tracker.DeviceId)) return;

            tracker.SilenceTimer = 0.0f;
            if (tracker.State == SensorConnectionState.Reconnecting || tracker.State == SensorConnectionState.Connecting)
            {
                tracker.State = SensorConnectionState.Connected;
                tracker.CurrentBackoff = InitialBackoffSeconds;
                tracker.ReconnectAttempts = 0;
            }
        }

        public void NotifyDisconnected(SensorSlot slot)
        {
            ref SlotTracker tracker = ref _slots[(int)slot];
            if (string.IsNullOrEmpty(tracker.DeviceId)) return;

            tracker.State = SensorConnectionState.Reconnecting;
            tracker.ReconnectCountdown = tracker.CurrentBackoff;
        }

        public SensorConnectionState GetState(SensorSlot slot) => _slots[(int)slot].State;
        public float GetPacketAge(SensorSlot slot) => _slots[(int)slot].SilenceTimer;
        public string GetDeviceId(SensorSlot slot) => _slots[(int)slot].DeviceId;
        public string GetDisplayName(SensorSlot slot) => _slots[(int)slot].DisplayName;
        public int GetReconnectAttempts(SensorSlot slot) => _slots[(int)slot].ReconnectAttempts;

        public void Tick(float dtSeconds)
        {
            if (dtSeconds <= 0.0f) return;

            for (int i = 0; i < _slots.Length; i++)
            {
                ref SlotTracker tracker = ref _slots[i];
                if (string.IsNullOrEmpty(tracker.DeviceId))
                {
                    continue;
                }

                if (tracker.State == SensorConnectionState.Connected)
                {
                    tracker.SilenceTimer += dtSeconds;
                    if (tracker.SilenceTimer >= PacketWatchdogTimeoutSeconds)
                    {
                        tracker.State = SensorConnectionState.Reconnecting;
                        tracker.ReconnectCountdown = 0.0f; // Trigger immediate reconnect attempt
                    }
                }
                else if (tracker.State == SensorConnectionState.Reconnecting)
                {
                    tracker.SilenceTimer += dtSeconds;
                    tracker.ReconnectCountdown -= dtSeconds;
                    if (tracker.ReconnectCountdown <= 0.0f)
                    {
                        tracker.ReconnectAttempts++;
                        tracker.ReconnectCountdown = tracker.CurrentBackoff;
                        tracker.CurrentBackoff = Math.Min(tracker.CurrentBackoff * 2.0f, MaxBackoffSeconds);
                        ReconnectRequested?.Invoke((SensorSlot)i, tracker.DeviceId);
                    }
                }
            }
        }
    }
}
