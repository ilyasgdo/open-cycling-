using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Velo.Hardware.Native
{
    /// <summary>
    /// Managed P/Invoke wrapper for native macOS/iOS CoreBluetooth (VeloBleMacOS) and
    /// Windows WinRT BLE plugins. Uses a pre-allocated ring buffer for characteristic notifications
    /// to guarantee 0 B GC Alloc on 4 Hz sensor streams.
    /// </summary>
    public sealed class NativeBleTransport : IBleTransport
    {
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
        private const string PluginName = "VeloBleMacOS";
#elif UNITY_IOS
        private const string PluginName = "__Internal";
#else
        private const string PluginName = "VeloBleNative";
#endif

        private const int PacketRingCapacity = 64;
        private const int MaxBlePayloadBytes = 64;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DiscoveredNativeCb(IntPtr deviceId, IntPtr name, int rssi, ushort service16);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void ConnectedNativeCb(IntPtr deviceId);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DisconnectedNativeCb(IntPtr deviceId, IntPtr reason);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void CharValueNativeCb(IntPtr deviceId, IntPtr charUuid, IntPtr dataPtr, int length);

#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_IOS || UNITY_STANDALONE_WIN
        [DllImport(PluginName)] private static extern void VeloBle_Init(DiscoveredNativeCb d, ConnectedNativeCb c, DisconnectedNativeCb dc, CharValueNativeCb cv);
        [DllImport(PluginName)] private static extern int VeloBle_IsPoweredOn();
        [DllImport(PluginName)] private static extern void VeloBle_StartScan();
        [DllImport(PluginName)] private static extern void VeloBle_StopScan();
        [DllImport(PluginName)] private static extern void VeloBle_Connect(string deviceId);
        [DllImport(PluginName)] private static extern void VeloBle_Disconnect(string deviceId);
        [DllImport(PluginName)] private static extern void VeloBle_Subscribe(string deviceId, string charUuid16);
        [DllImport(PluginName)] private static extern void VeloBle_Write(string deviceId, string charUuid16, byte[] data, int length, int withResponse);
        [DllImport(PluginName)] private static extern void VeloBle_Shutdown();
#endif

        private struct RingSlot
        {
            public string DeviceId;
            public string CharUuid;
            public byte[] Buffer;
            public int Length;
        }

        private static NativeBleTransport _activeInstance;
        private readonly ConcurrentQueue<BleDeviceInfo> _discoveredQueue = new ConcurrentQueue<BleDeviceInfo>();
        private readonly ConcurrentQueue<string> _connectedQueue = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<(string, string)> _disconnectedQueue = new ConcurrentQueue<(string, string)>();

        // Pre-allocated ring buffer for Zero-GC characteristic packets
        private readonly object _ringLock = new object();
        private readonly RingSlot[] _packetRing = new RingSlot[PacketRingCapacity];
        private readonly byte[] _dispatchScratch = new byte[MaxBlePayloadBytes];
        private int _ringHead;
        private int _ringCount;

        // Cached known strings to avoid repeated UTF-8 string allocations in hot callbacks
        private readonly Dictionary<int, string> _knownDeviceIdCache = new Dictionary<int, string>(16);
        private readonly byte[] _writeScratch = new byte[32];
        private bool _initialized;

        public bool IsBluetoothPoweredOn
        {
            get
            {
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_IOS || UNITY_STANDALONE_WIN
                return _initialized && VeloBle_IsPoweredOn() != 0;
#else
                return false;
#endif
            }
        }

        public event Action<BleDeviceInfo> DeviceDiscovered;
        public event Action<string> DeviceConnected;
        public event Action<string, string> DeviceDisconnected;
        public event BleCharacteristicDataHandler CharacteristicValueChanged;

        public NativeBleTransport()
        {
            for (int i = 0; i < PacketRingCapacity; i++)
            {
                _packetRing[i].Buffer = new byte[MaxBlePayloadBytes];
            }

            _activeInstance = this;
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_IOS || UNITY_STANDALONE_WIN
            try
            {
                VeloBle_Init(OnDiscoveredStatic, OnConnectedStatic, OnDisconnectedStatic, OnCharValueStatic);
                _initialized = true;
            }
            catch (DllNotFoundException)
            {
                _initialized = false;
            }
#endif
        }

        public void StartScan(string[] serviceUuids)
        {
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_IOS || UNITY_STANDALONE_WIN
            if (_initialized) VeloBle_StartScan();
#endif
        }

        public void StopScan()
        {
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_IOS || UNITY_STANDALONE_WIN
            if (_initialized) VeloBle_StopScan();
#endif
        }

        public void Connect(string deviceId)
        {
            CacheDeviceId(deviceId);
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_IOS || UNITY_STANDALONE_WIN
            if (_initialized) VeloBle_Connect(deviceId);
#endif
        }

        public void Disconnect(string deviceId)
        {
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_IOS || UNITY_STANDALONE_WIN
            if (_initialized) VeloBle_Disconnect(deviceId);
#endif
        }

        public void SubscribeCharacteristic(string deviceId, string serviceUuid, string characteristicUuid, bool isIndication)
        {
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_IOS || UNITY_STANDALONE_WIN
            if (_initialized) VeloBle_Subscribe(deviceId, ExtractShortUuid(characteristicUuid));
#endif
        }

        public void WriteCharacteristic(string deviceId, string serviceUuid, string characteristicUuid, ReadOnlySpan<byte> data, bool withResponse)
        {
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_IOS || UNITY_STANDALONE_WIN
            if (!_initialized || data.Length <= 0 || data.Length > _writeScratch.Length) return;
            data.CopyTo(_writeScratch);
            VeloBle_Write(deviceId, ExtractShortUuid(characteristicUuid), _writeScratch, data.Length, withResponse ? 1 : 0);
#endif
        }

        public void PumpEvents()
        {
            while (_discoveredQueue.TryDequeue(out BleDeviceInfo dev))
            {
                CacheDeviceId(dev.DeviceId);
                DeviceDiscovered?.Invoke(dev);
            }
            while (_connectedQueue.TryDequeue(out string devId))
            {
                DeviceConnected?.Invoke(devId);
            }
            while (_disconnectedQueue.TryDequeue(out (string devId, string reason) disc))
            {
                DeviceDisconnected?.Invoke(disc.devId, disc.reason);
            }

            while (TryDequeuePacket(out string devId, out string charUuid, out int length))
            {
                CharacteristicValueChanged?.Invoke(devId, charUuid, new ReadOnlySpan<byte>(_dispatchScratch, 0, length));
            }
        }

        private bool TryDequeuePacket(out string devId, out string charUuid, out int length)
        {
            lock (_ringLock)
            {
                if (_ringCount == 0)
                {
                    devId = null;
                    charUuid = null;
                    length = 0;
                    return false;
                }

                ref RingSlot slot = ref _packetRing[_ringHead];
                devId = slot.DeviceId;
                charUuid = slot.CharUuid;
                length = slot.Length;
                Buffer.BlockCopy(slot.Buffer, 0, _dispatchScratch, 0, length);

                _ringHead = (_ringHead + 1) % PacketRingCapacity;
                _ringCount--;
                return true;
            }
        }

        private void CacheDeviceId(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return;
            int hash = ComputeAsciiHash(deviceId);
            lock (_ringLock)
            {
                _knownDeviceIdCache[hash] = deviceId;
            }
        }

        public void Dispose()
        {
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_IOS || UNITY_STANDALONE_WIN
            if (_initialized)
            {
                VeloBle_Shutdown();
                _initialized = false;
            }
#endif
            if (_activeInstance == this)
            {
                _activeInstance = null;
            }
        }

        private static string ExtractShortUuid(string uuid128)
        {
            if (uuid128 == BleUuids.CharFtmsIndoorBikeData) return "2ad2";
            if (uuid128 == BleUuids.CharFtmsControlPoint) return "2ad9";
            if (uuid128 == BleUuids.CharCpsMeasurement) return "2a63";
            if (uuid128 == BleUuids.CharHrsMeasurement) return "2a37";
            if (uuid128 == BleUuids.CharCscMeasurement) return "2a5b";
            return uuid128 ?? string.Empty;
        }

        private static string ResolveKnownCharUuid(IntPtr charUuidPtr)
        {
            if (charUuidPtr == IntPtr.Zero) return string.Empty;
            // Match known 4-char BLE UUIDs directly from native ASCII bytes with 0 string alloc
            byte b0 = Marshal.ReadByte(charUuidPtr, 0);
            byte b1 = Marshal.ReadByte(charUuidPtr, 1);
            byte b2 = Marshal.ReadByte(charUuidPtr, 2);
            byte b3 = Marshal.ReadByte(charUuidPtr, 3);
            if (b0 == (byte)'2' && (b1 == (byte)'a' || b1 == (byte)'A'))
            {
                if ((b2 == (byte)'d' || b2 == (byte)'D') && b3 == (byte)'2') return BleUuids.CharFtmsIndoorBikeData;
                if ((b2 == (byte)'d' || b2 == (byte)'D') && b3 == (byte)'9') return BleUuids.CharFtmsControlPoint;
                if (b2 == (byte)'6' && b3 == (byte)'3') return BleUuids.CharCpsMeasurement;
                if (b2 == (byte)'3' && b3 == (byte)'7') return BleUuids.CharHrsMeasurement;
                if (b2 == (byte)'5' && (b3 == (byte)'b' || b3 == (byte)'B')) return BleUuids.CharCscMeasurement;
            }
            return Marshal.PtrToStringUTF8(charUuidPtr) ?? string.Empty;
        }

        private static int ComputeAsciiHash(string s)
        {
            unchecked
            {
                int hash = 23;
                for (int i = 0; i < s.Length; i++) hash = hash * 31 + s[i];
                return hash;
            }
        }

        private static int ComputeNativeAsciiHash(IntPtr ptr)
        {
            unchecked
            {
                int hash = 23;
                int offset = 0;
                while (offset < 64)
                {
                    byte b = Marshal.ReadByte(ptr, offset++);
                    if (b == 0) break;
                    hash = hash * 31 + b;
                }
                return hash;
            }
        }

        private static void OnDiscoveredStatic(IntPtr deviceId, IntPtr name, int rssi, ushort service16)
        {
            _activeInstance?._discoveredQueue.Enqueue(new BleDeviceInfo(
                Marshal.PtrToStringUTF8(deviceId) ?? string.Empty,
                Marshal.PtrToStringUTF8(name) ?? "Sensor",
                rssi,
                service16));
        }

        private static void OnConnectedStatic(IntPtr deviceId)
        {
            _activeInstance?._connectedQueue.Enqueue(Marshal.PtrToStringUTF8(deviceId) ?? string.Empty);
        }

        private static void OnDisconnectedStatic(IntPtr deviceId, IntPtr reason)
        {
            _activeInstance?._disconnectedQueue.Enqueue((
                Marshal.PtrToStringUTF8(deviceId) ?? string.Empty,
                Marshal.PtrToStringUTF8(reason) ?? string.Empty));
        }

        private static void OnCharValueStatic(IntPtr deviceId, IntPtr charUuid, IntPtr dataPtr, int length)
        {
            NativeBleTransport inst = _activeInstance;
            if (inst == null || dataPtr == IntPtr.Zero || length <= 0 || length > MaxBlePayloadBytes) return;

            string resolvedChar = ResolveKnownCharUuid(charUuid);
            int devHash = ComputeNativeAsciiHash(deviceId);

            lock (inst._ringLock)
            {
                if (inst._ringCount >= PacketRingCapacity)
                {
                    // Drop oldest packet cleanly under extreme backpressure without allocating
                    inst._ringHead = (inst._ringHead + 1) % PacketRingCapacity;
                    inst._ringCount--;
                }

                if (!inst._knownDeviceIdCache.TryGetValue(devHash, out string resolvedDev))
                {
                    resolvedDev = Marshal.PtrToStringUTF8(deviceId) ?? string.Empty;
                    inst._knownDeviceIdCache[devHash] = resolvedDev;
                }

                int tail = (inst._ringHead + inst._ringCount) % PacketRingCapacity;
                ref RingSlot slot = ref inst._packetRing[tail];
                slot.DeviceId = resolvedDev;
                slot.CharUuid = resolvedChar;
                slot.Length = length;
                Marshal.Copy(dataPtr, slot.Buffer, 0, length);
                inst._ringCount++;
            }
        }
    }
}
