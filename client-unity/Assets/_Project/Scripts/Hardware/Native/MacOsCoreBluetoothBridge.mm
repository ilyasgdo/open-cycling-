// Native macOS / iOS CoreBluetooth C-ABI plugin for VELO (FTMS 0x1826, CPS 0x1818, HRS 0x180D, CSC 0x1816).
// Build to Unity plugin bundle via scripts/build_macos_ble.sh.

#import <Foundation/Foundation.h>
#import <CoreBluetooth/CoreBluetooth.h>
#include <stdint.h>
#include <string.h>

typedef void (*VeloBleDiscoveredCb)(const char* deviceId, const char* name, int32_t rssi, uint16_t service16);
typedef void (*VeloBleConnectedCb)(const char* deviceId);
typedef void (*VeloBleDisconnectedCb)(const char* deviceId, const char* reason);
typedef void (*VeloBleCharValueCb)(const char* deviceId, const char* charUuid, const uint8_t* data, int32_t length);

@interface VeloCoreBluetoothDelegate : NSObject <CBCentralManagerDelegate, CBPeripheralDelegate>
@property (nonatomic, strong) CBCentralManager* central;
@property (nonatomic, strong) NSMutableDictionary<NSString*, CBPeripheral*>* peripherals;
@property (nonatomic, strong) NSMutableDictionary<NSString*, NSMutableDictionary<NSString*, CBCharacteristic*>*>* characteristics;
@property (nonatomic, assign) VeloBleDiscoveredCb onDiscovered;
@property (nonatomic, assign) VeloBleConnectedCb onConnected;
@property (nonatomic, assign) VeloBleDisconnectedCb onDisconnected;
@property (nonatomic, assign) VeloBleCharValueCb onCharValue;
@property (nonatomic, assign) BOOL isPoweredOn;
@end

@implementation VeloCoreBluetoothDelegate

- (instancetype)init {
    self = [super init];
    if (self) {
        _peripherals = [NSMutableDictionary dictionary];
        _characteristics = [NSMutableDictionary dictionary];
        dispatch_queue_t bleQueue = dispatch_queue_create("com.velo.corebluetooth", DISPATCH_QUEUE_SERIAL);
        _central = [[CBCentralManager alloc] initWithDelegate:self queue:bleQueue];
    }
    return self;
}

- (void)centralManagerDidUpdateState:(CBCentralManager*)central {
    self.isPoweredOn = (central.state == CBManagerStatePoweredOn);
}

- (void)centralManager:(CBCentralManager*)central
 didDiscoverPeripheral:(CBPeripheral*)peripheral
     advertisementData:(NSDictionary<NSString*, id>*)advertisementData
                  RSSI:(NSNumber*)RSSI {
    NSString* uuid = peripheral.identifier.UUIDString;
    self.peripherals[uuid] = peripheral;
    NSString* name = peripheral.name ?: (advertisementData[CBAdvertisementDataLocalNameKey] ?: @"Unknown Sensor");

    uint16_t primarySvc = 0x1826;
    NSArray<CBUUID*>* svcUuids = advertisementData[CBAdvertisementDataServiceUUIDsKey];
    if (svcUuids.count > 0 && svcUuids[0].data.length == 2) {
        const uint8_t* bytes = (const uint8_t*)svcUuids[0].data.bytes;
        primarySvc = (uint16_t)((bytes[0] << 8) | bytes[1]);
    }

    if (self.onDiscovered) {
        self.onDiscovered(uuid.UTF8String, name.UTF8String, RSSI.intValue, primarySvc);
    }
}

- (void)centralManager:(CBCentralManager*)central didConnectPeripheral:(CBPeripheral*)peripheral {
    peripheral.delegate = self;
    [peripheral discoverServices:@[
        [CBUUID UUIDWithString:@"1826"],
        [CBUUID UUIDWithString:@"1818"],
        [CBUUID UUIDWithString:@"180D"],
        [CBUUID UUIDWithString:@"1816"]
    ]];
}

- (void)centralManager:(CBCentralManager*)central didDisconnectPeripheral:(CBPeripheral*)peripheral error:(NSError*)error {
    NSString* uuid = peripheral.identifier.UUIDString;
    [self.characteristics removeObjectForKey:uuid];
    if (self.onDisconnected) {
        const char* reason = error ? error.localizedDescription.UTF8String : "Disconnected";
        self.onDisconnected(uuid.UTF8String, reason);
    }
}

- (void)peripheral:(CBPeripheral*)peripheral didDiscoverServices:(NSError*)error {
    if (error) return;
    for (CBService* service in peripheral.services) {
        [peripheral discoverCharacteristics:nil forService:service];
    }
}

- (void)peripheral:(CBPeripheral*)peripheral didDiscoverCharacteristicsForService:(CBService*)service error:(NSError*)error {
    if (error) return;
    NSString* devId = peripheral.identifier.UUIDString;
    NSMutableDictionary<NSString*, CBCharacteristic*>* map = self.characteristics[devId];
    if (!map) {
        map = [NSMutableDictionary dictionary];
        self.characteristics[devId] = map;
    }
    for (CBCharacteristic* ch in service.characteristics) {
        NSString* fullUuid = ch.UUID.UUIDString.lowercaseString;
        map[fullUuid] = ch;
    }
    if (self.onConnected) {
        self.onConnected(devId.UTF8String);
    }
}

- (void)peripheral:(CBPeripheral*)peripheral didUpdateValueForCharacteristic:(CBCharacteristic*)characteristic error:(NSError*)error {
    if (error || !characteristic.value || !self.onCharValue) return;
    NSString* devId = peripheral.identifier.UUIDString;
    NSString* chUuid = characteristic.UUID.UUIDString.lowercaseString;
    self.onCharValue(
        devId.UTF8String,
        chUuid.UTF8String,
        (const uint8_t*)characteristic.value.bytes,
        (int32_t)characteristic.value.length);
}

@end

static VeloCoreBluetoothDelegate* g_delegate = nil;

extern "C" {

void VeloBle_Init(
    VeloBleDiscoveredCb onDiscovered,
    VeloBleConnectedCb onConnected,
    VeloBleDisconnectedCb onDisconnected,
    VeloBleCharValueCb onCharValue) {
    if (!g_delegate) {
        g_delegate = [[VeloCoreBluetoothDelegate alloc] init];
    }
    g_delegate.onDiscovered = onDiscovered;
    g_delegate.onConnected = onConnected;
    g_delegate.onDisconnected = onDisconnected;
    g_delegate.onCharValue = onCharValue;
}

int32_t VeloBle_IsPoweredOn(void) {
    return (g_delegate && g_delegate.isPoweredOn) ? 1 : 0;
}

void VeloBle_StartScan(void) {
    if (!g_delegate || !g_delegate.isPoweredOn) return;
    [g_delegate.central scanForPeripheralsWithServices:@[
        [CBUUID UUIDWithString:@"1826"],
        [CBUUID UUIDWithString:@"1818"],
        [CBUUID UUIDWithString:@"180D"],
        [CBUUID UUIDWithString:@"1816"]
    ] options:@{ CBCentralManagerScanOptionAllowDuplicatesKey: @NO }];
}

void VeloBle_StopScan(void) {
    if (!g_delegate) return;
    [g_delegate.central stopScan];
}

void VeloBle_Connect(const char* deviceId) {
    if (!g_delegate || !deviceId) return;
    CBPeripheral* p = g_delegate.peripherals[[NSString stringWithUTF8String:deviceId]];
    if (p) {
        [g_delegate.central connectPeripheral:p options:nil];
    }
}

void VeloBle_Disconnect(const char* deviceId) {
    if (!g_delegate || !deviceId) return;
    CBPeripheral* p = g_delegate.peripherals[[NSString stringWithUTF8String:deviceId]];
    if (p) {
        [g_delegate.central cancelPeripheralConnection:p];
    }
}

void VeloBle_Subscribe(const char* deviceId, const char* charUuid16) {
    if (!g_delegate || !deviceId || !charUuid16) return;
    NSString* dev = [NSString stringWithUTF8String:deviceId];
    NSString* key = [NSString stringWithUTF8String:charUuid16].lowercaseString;
    CBPeripheral* p = g_delegate.peripherals[dev];
    CBCharacteristic* ch = g_delegate.characteristics[dev][key];
    if (p && ch) {
        [p setNotifyValue:YES forCharacteristic:ch];
    }
}

void VeloBle_Write(const char* deviceId, const char* charUuid16, const uint8_t* data, int32_t length, int32_t withResponse) {
    if (!g_delegate || !deviceId || !charUuid16 || !data || length <= 0) return;
    NSString* dev = [NSString stringWithUTF8String:deviceId];
    NSString* key = [NSString stringWithUTF8String:charUuid16].lowercaseString;
    CBPeripheral* p = g_delegate.peripherals[dev];
    CBCharacteristic* ch = g_delegate.characteristics[dev][key];
    if (p && ch) {
        NSData* payload = [NSData dataWithBytes:data length:(NSUInteger)length];
        CBCharacteristicWriteType writeType = withResponse ? CBCharacteristicWriteWithResponse : CBCharacteristicWriteWithoutResponse;
        [p writeValue:payload forCharacteristic:ch type:writeType];
    }
}

void VeloBle_Shutdown(void) {
    if (!g_delegate) return;
    [g_delegate.central stopScan];
    g_delegate = nil;
}

} // extern "C"
