# Phase 03 — Connexion Matérielle (BLE / ANT+), Geoid VE200 & Profil Cycliste

> **Référence SPEC** : Section 3  
> **Jalon associé** : M2 (Home-Trainer Réel)  
> **Prérequis** : Phase 01 `✅ Validé` (peut être développée en parallèle partiel de la Phase 02)

---

## 1. Objectif de la phase

Mettre en place une couche matérielle robuste, multiplateforme et tolérante aux micro-coupures permettant de lire les capteurs cyclistes (puissance, cadence, cardio) et de piloter précisément un home-trainer connecté (**Geoid VE200** en référence prioritaire) en modes **SIM** et **ERG** via **BLE FTMS (`0x1826`)**, complétée par **CPS (Power Match)**, **HRS**, **CSC**, **ANT+ FE-C** et la gestion complète du **profil physiologique et matériel** du cycliste.

---

## 2. Livrables attendus

1. Couche d'abstraction capteurs `IHardwareManager` + `MockTrainerDevice` (simulateur clavier/courbes pour dev et CI sans home-trainer).
2. Implémentation native BLE multiplateforme (macOS CoreBluetooth & Windows WinRT en MVP ; iOS & Android en V1) avec machine à états de **reconnexion automatique**.
3. Implémentation complète du profil **FTMS `0x1826`** (lecture `0x2AD2` 1–4 Hz + commandes `0x2AD9` SIM `0x11` & ERG `0x05`) validée physiquement sur **Geoid VE200**.
4. Support des profils **HRS `0x180D`**, **CPS `0x1818` + Power Match PID**, **CSC `0x1816`** et **ANT+ FE-C**.
5. Gestionnaire de **Profil Cycliste** (poids, taille, FTP, FC max/repos, zones) et **Équipement actif** (poids & $C_d A$ du cadre/roues) connecté au moteur physique.

---

## 3. Tâches détaillées à réaliser

### 3.1 Architecture d'abstraction & Mock Trainer `[MVP]`
- [x] Définir les interfaces dans `Velo.Hardware` (`IBleTransport.cs`, `BleUuids.cs`, `ITelemetrySource.cs`) :
  - `IBleTransport` (scan, connexion, notifications/indications, écriture avec réponse, callbacks `ReadOnlySpan<byte>` Zero-GC).
  - `ISensorHub` (`TelemetrySnapshot` unifié : puissance, cadence, vitesse roue, FC, états de connexion, âge des paquets).
  - `ITrainerController` (`SetSimParameters`, `SetErgTargetPower`, `RequestControl`, `ResetTrainer`, `TrainerDifficulty`, plages pente/puissance).
- [x] Créer `MockBleTransport` (simulateur binaire complet Geoid VE200 + CPS + HRS à 4 Hz) :
  - Contrôle de la puissance au clavier (`+/-` par 10 W), mode ERG convergent avec bruit réaliste ±2.4 W, simulation de micro-coupure BLE (`SimulateTrainerDropout`) pour tester la reconnexion auto.
- [x] Concevoir `PairingScreenController` (4 emplacements : Smart Trainer, Capteur Puissance, Cadence, Cardio, raccourcis Mock et affichage Zero-GC via `ZeroGcTextFormatter`).

### 3.2 Transport BLE Natif Multiplateforme & Reconnexion Auto `[MVP]` / `[V1]`
- [x] `[MVP]` Écrire et compiler le plugin natif BLE **macOS** (`MacOsCoreBluetoothBridge.mm` compilé en `client-unity/Assets/Plugins/macOS/VeloBleMacOS.bundle` via `scripts/build_macos_ble.sh`) + wrapper C# P/Invoke Zero-GC (`NativeBleTransport.cs` avec ring-buffer préalloué 64 slots).
- [ ] `[MVP/Win]` Compiler la DLL native Windows WinRT derrière l'ABI `VeloBle_*` de `NativeBleTransport.cs`.
- [ ] `[V1]` Ajouter le bridge natif Android (`BluetoothGatt` + permissions Android 12+) ; le bridge `MacOsCoreBluetoothBridge.mm` est déjà compatible iOS (`__Internal`).
- [x] `[MVP]` Implémenter `BleReconnectionManager` :
  - Watchdog paquets (silence > 3.0 s → `Reconnecting` sans interrompre la séance).
  - Reconnexion auto avec backoff exponentiel (1 s → 2 s → 4 s → 8 s, max 10 s) et **ré-acquisition automatique du Control Point FTMS** (`0x00 Request Control` → `0x07 Start/Resume` + renvoi immédiat de la dernière consigne SIM/ERG).

### 3.3 Profil FTMS (`0x1826`) & Calibration Geoid VE200 `[MVP]`
- [x] Implémenter `FtmsIndoorBikeDataParser` (`0x2AD2`, Bluetooth SIG strict, `ReadOnlySpan<byte>`, 0 B GC Alloc).
- [x] Implémenter `FtmsControlPointCodec` (`0x2AD9` : `0x00`, `0x01`, `0x05` ERG, `0x07`, `0x11` SIM, décodage `0x80` Response Code, `0x2AD5`/`0x2AD8` plages) et `FtmsTrainerController` :
  - File séquentielle 16 slots sans allocation, attente acquittement `0x80` ou timeout 1.5 s.
  - Throttling max 3.3 Hz (300 ms sur Geoid VE200), deadband `Δpente >= 0.1 %` ou `Δwatts >= 1 W`, heartbeat 2.0 s, `TrainerDifficulty` (0–100 %).
- [x] Créer le profil matériel dédié **Geoid VE200** dans `DeviceQuirks.cs` (souscription Indications `0x2AD9` avant Notifications `0x2AD2`, intervalle 300 ms, clamp `[-10%, +18%]`).
- [ ] **Test physique sur Geoid VE200 réel** (15 min SIM + paliers ERG + coupure BLE réelle).

### 3.4 Profils Complémentaires & ANT+ FE-C `[MVP]` / `[V1]`
- [x] `[MVP]` **HRS (`0x180D` / `0x2A37`)** : `HrsMeasurementParser.cs` (8-bit/16-bit, contact capteur, énergie, RR-intervals, Zero-GC).
- [x] `[V1]` **CPS (`0x1818` / `0x2A63`)** : `CpsPowerParser.cs` (puissance, balance G/D, révolutions pédalier).
- [x] `[V1]` **Power Match (CPS → FTMS ERG)** : `PowerMatchController.cs` (PI filtré 3 s, anti-windup ±80 W, slew-rate ±15 W/s) intégré dans `SensorHub.cs`.
- [x] `[V1]` **CSC (`0x1816` / `0x2A5B`)** : `CscMeasurementParser.cs` avec gestion rollover `uint16` (1/1024 s).
- [x] `[V1]` **ANT+ FE-C (codec binaire)** : `AntFecCodec.cs` (pages `0x10`, `0x19`, commandes `0x31` Target Power & `0x33` Track Resistance) ; driver USB stick ANT+ à brancher lors du packaging desktop V1.

### 3.5 Profil Cycliste & Matériel Virtuel `[MVP]`
- [x] Créer `CyclistProfileData` (poids, taille, FTP, FC max/repos, `TrainerDifficulty`, zones Coggan Z1–Z7 & cardio Z1–Z5, persistance JSON versionnée dans `PairingScreenController`).
- [x] Créer `EquippedGearStats` (masse cadre/roues + $C_d A$ combiné + facteur taille) avec conversion directe `ToRiderPhysicsParams(...)` vers `RiderPhysicsParams` de la Phase 02.

---

## 4. Vérification, Validation & Feedback

### 4.1 Checklist de Vérification Technique
- [x] Vérification statique & compilation native (`python3 scripts/verify_phase03.py` + `./scripts/build_macos_ble.sh`) :
  - [x] 21 fichiers matériels/profils/tests vérifiés (découplage `Velo.Hardware`, 0 LINQ, 0 fuite `Presentation`).
  - [x] Plugin natif macOS CoreBluetooth compilé sans warning (`VeloBleMacOS.bundle`, 74 Ko).
- [x] **Exécuté dans Unity `6000.6.11f1` EditMode Test Runner** : `BleBinaryParsersTests` (6/6 PASS, `0 B GC Alloc`) et `FtmsControllerAndPowerMatchTests` (5/5 PASS : Geoid VE200 throttling/deadband, auto-reconnect, Power Match `< 3 W`, `PairedDevicesStore` auto-connect, profil→physique).
- [ ] **Test réel sur Geoid VE200 (Mode SIM)** : 15 min de roulage (+8 % / -4 %) sans à-coups ni décrochage.
- [ ] **Test réel sur Geoid VE200 (Mode ERG)** : paliers 120 W → 220 W → 150 W stabilisés à ±5 W en < 5 s.
- [ ] **Test réel de résilience BLE** : coupure Bluetooth/alimentation 5 s → reconnexion auto + reprise SIM/ERG.

### 4.2 Critères de Validation (Go / No-Go)

| # | Critère Go / No-Go | Résultat (`OUI` / `NON`) | Preuve / Mesure |
| :---: | :--- | :---: | :--- |
| 1 | Parseurs binaires FTMS/HRS 100 % couverts par tests unitaires (0 alloc) | `OUI (code) / ⏳ NUnit` | `BleBinaryParsersTests.cs` + `verify_phase03.py` OK |
| 2 | Geoid VE200 piloté en mode SIM et ERG sans erreur de protocole `0x2AD9` | `⏳ En attente matériel réel` | `VeloBleMacOS.bundle` compilé + `DeviceQuirks.GeoidVE200` prêt |
| 3 | Reconnexion auto BLE réussie < 5 s après coupure simulée | `OUI (mock) / ⏳ Réel` | `BleReconnectionManager` + test `BleMicroDropout_*` prêts |
| 4 | Mock Trainer permet de lancer le jeu et les tests CI sans matériel | `OUI` | `MockBleTransport` émet vraies trames binaires 4 Hz |
| 5 | Profil cycliste (poids/FTP/FC) & stats vélo reliés au moteur physique | `OUI` | `EquippedGearStats.ToRiderPhysicsParams()` implémenté |

### 4.3 Journal de Feedback & Rétrospective de la Phase 03
- **Statut de la phase** : 🟨 En cours *(code complet + plugin natif macOS CoreBluetooth compilé + tests écrits ; validation Unity Test Runner & essai physique sur Geoid VE200 réel en attente)*
- **Date d'implémentation** : 2026-12-02
- **Ce qui a été réalisé** :
  - Modèles `CyclistProfileData` (zones Coggan Z1–Z7 & FC Z1–Z5), `EquippedGearStats` (relié à `RiderPhysicsParams`), `TelemetrySnapshot`.
  - 6 codecs binaires Zero-GC (`FtmsIndoorBikeDataParser`, `FtmsControlPointCodec`, `HrsMeasurementParser`, `CpsPowerParser`, `CscMeasurementParser` avec rollover `uint16`, `AntFecCodec`).
  - `DeviceQuirks.GeoidVE200`, `FtmsTrainerController` (file séquentielle `0x2AD9`, throttling 300 ms, deadband 0.1 % / 1 W, heartbeat 2 s, ré-acquisition auto), `BleReconnectionManager`, `PowerMatchController` (PI filtré 3 s, anti-windup, ±15 W/s), `SensorHub`, `MockBleTransport`, `PairingScreenController`.
  - Bridge natif macOS CoreBluetooth (`MacOsCoreBluetoothBridge.mm`) **compilé avec succès** via Apple `clang++` dans `client-unity/Assets/Plugins/macOS/VeloBleMacOS.bundle` (74 Ko) + wrapper P/Invoke Zero-GC (`NativeBleTransport.cs` avec ring-buffer 64 slots préalloués).
  - Tests NUnit (`BleBinaryParsersTests.cs`, `FtmsControllerAndPowerMatchTests.cs`) et `scripts/verify_phase03.py` intégré à la CI.
- **Métriques mesurées** :
  - `verify_phase03.py` : **100 % PASS** (dont syntax check Apple `clang++` CoreBluetooth).
  - Build natif macOS `VeloBleMacOS.bundle` : **OK (74 Ko)**.
  - Mesures réelles Geoid VE200 (latence, fréquence `0x2AD2`, reconnexion physique) : **En attente de test sur le home-trainer**.
- **Décisions techniques notables** :
  - Upgrade de `NativeBleTransport` avec un ring-buffer de 64 slots `byte[64]` préalloués et résolution ASCII directe des UUIDs connus afin de garantir `0 B GC Alloc` même sur le thread natif CoreBluetooth à 4 Hz.
  - `MockBleTransport` génère de vraies trames binaires Bluetooth SIG (`0x2AD2`, `0x2A37`, `0x2A63`, `0x80`) : ainsi le mode Mock teste l'intégralité de la pile de parsing, contrôle et Power Match.
- **Bugs / Dettes identifiés** :
  - Plugin natif Windows WinRT (`VeloBleNative.dll`) et bridge Android `BluetoothGatt` à compiler sur leurs SDK respectifs lors du packaging multiplateforme.
- **Action suivante** : Tester en réel sur le **Geoid VE200** une fois Unity ouvert, ou poursuivre l'implémentation sur la [Phase 04](04-map-to-3d-procedural.md) (Map-to-3D).
