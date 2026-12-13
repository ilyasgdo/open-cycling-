using System;
using System.IO;
using UnityEngine;
using Velo.Core.Data;

namespace Velo.Hardware
{
    [Serializable]
    public struct PairedSlotRecord
    {
        public SensorSlot Slot;
        public string DeviceId;
        public string DisplayName;
    }

    [Serializable]
    public sealed class PairedDevicesSnapshot
    {
        public int SchemaVersion = 1;
        public PairedSlotRecord[] Slots = new PairedSlotRecord[4];
    }

    /// <summary>
    /// Persists the last paired BLE devices per SensorSlot to disk (paired_devices.json)
    /// so SensorHub can auto-connect on startup without re-scanning manually.
    /// </summary>
    public sealed class PairedDevicesStore
    {
        private readonly string _filePath;
        private PairedDevicesSnapshot _data = new PairedDevicesSnapshot();

        public PairedDevicesStore(string filePath)
        {
            _filePath = filePath;
            Load();
        }

        public void Load()
        {
            if (string.IsNullOrEmpty(_filePath) || !File.Exists(_filePath))
            {
                _data = new PairedDevicesSnapshot();
                return;
            }

            try
            {
                string json = File.ReadAllText(_filePath);
                PairedDevicesSnapshot loaded = JsonUtility.FromJson<PairedDevicesSnapshot>(json);
                if (loaded != null && loaded.Slots != null && loaded.Slots.Length == 4)
                {
                    _data = loaded;
                }
            }
            catch (Exception)
            {
                _data = new PairedDevicesSnapshot();
            }
        }

        public void SaveSlot(SensorSlot slot, string deviceId, string displayName)
        {
            int idx = (int)slot;
            if (idx < 0 || idx >= 4) return;
            _data.Slots[idx] = new PairedSlotRecord
            {
                Slot = slot,
                DeviceId = deviceId ?? string.Empty,
                DisplayName = displayName ?? string.Empty
            };
            Flush();
        }

        public void ClearSlot(SensorSlot slot)
        {
            int idx = (int)slot;
            if (idx < 0 || idx >= 4) return;
            _data.Slots[idx] = default;
            Flush();
        }

        public bool TryGetSlot(SensorSlot slot, out PairedSlotRecord record)
        {
            int idx = (int)slot;
            if (idx >= 0 && idx < 4 && !string.IsNullOrEmpty(_data.Slots[idx].DeviceId))
            {
                record = _data.Slots[idx];
                return true;
            }
            record = default;
            return false;
        }

        public int AutoConnectSavedDevices(ISensorHub hub)
        {
            if (hub == null) return 0;
            int connectedCount = 0;
            for (int i = 0; i < 4; i++)
            {
                PairedSlotRecord rec = _data.Slots[i];
                if (!string.IsNullOrEmpty(rec.DeviceId))
                {
                    hub.PairDevice(rec.Slot, rec.DeviceId, rec.DisplayName);
                    connectedCount++;
                }
            }
            return connectedCount;
        }

        private void Flush()
        {
            if (string.IsNullOrEmpty(_filePath)) return;
            string dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(_filePath, JsonUtility.ToJson(_data, prettyPrint: true));
        }
    }
}
