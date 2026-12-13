namespace Velo.Hardware
{
    /// <summary>
    /// Standard Bluetooth SIG 16-bit and 128-bit UUIDs for cycling sensors and FTMS smart trainers.
    /// </summary>
    public static class BleUuids
    {
        // Fitness Machine Service (FTMS) - Smart Trainers (e.g., Geoid VE200)
        public const ushort ServiceFtms16 = 0x1826;
        public const string ServiceFtms = "00001826-0000-1000-8000-00805f9b34fb";
        public const string CharFtmsFeature = "00002acc-0000-1000-8000-00805f9b34fb";
        public const string CharFtmsIndoorBikeData = "00002ad2-0000-1000-8000-00805f9b34fb";
        public const string CharFtmsSupportedInclinationRange = "00002ad5-0000-1000-8000-00805f9b34fb";
        public const string CharFtmsSupportedPowerRange = "00002ad8-0000-1000-8000-00805f9b34fb";
        public const string CharFtmsControlPoint = "00002ad9-0000-1000-8000-00805f9b34fb";
        public const string CharFtmsStatus = "00002ada-0000-1000-8000-00805f9b34fb";

        // Cycling Power Service (CPS) - External Power Meters (Power Match)
        public const ushort ServiceCps16 = 0x1818;
        public const string ServiceCps = "00001818-0000-1000-8000-00805f9b34fb";
        public const string CharCpsMeasurement = "00002a63-0000-1000-8000-00805f9b34fb";

        // Heart Rate Service (HRS)
        public const ushort ServiceHrs16 = 0x180D;
        public const string ServiceHrs = "0000180d-0000-1000-8000-00805f9b34fb";
        public const string CharHrsMeasurement = "00002a37-0000-1000-8000-00805f9b34fb";

        // Cycling Speed and Cadence (CSC)
        public const ushort ServiceCsc16 = 0x1816;
        public const string ServiceCsc = "00001816-0000-1000-8000-00805f9b34fb";
        public const string CharCscMeasurement = "00002a5b-0000-1000-8000-00805f9b34fb";
    }
}
