# VELO — Guide Utilisateur Rapide

## 1. Lancer l'application en développement (Unity 6000.6+)

1. Ouvre le projet `client-unity` dans Unity `6000.6.11f1` (ou via `/Users/ilyas/.unity/bin/unity open client-unity`).
2. Ouvre la scène principale **`Assets/_Project/Scenes/MainRide.unity`**.
3. Clique sur **▶ Play**.

### Contrôles clavier en direct (Mode Simulateur / Mock Trainer)
| Touche | Action |
| :---: | :--- |
| **`T`** | Basculer à chaud entre **Thème v1 (Stylisé)** et **Thème v2 (Photoréaliste PBR)** |
| **`↑` / `↓`** | Augmenter / diminuer la puissance simulée (`±25 W`) |
| **`W`** | Démarrer / arrêter le Workout structuré (`.zwo` en mode ERG) |
| **`Q`** | Changer le profil graphique adaptatif (`Low` / `Medium` / `High` / `Ultra`) |

---

## 2. Appairer un Home-Trainer Bluetooth (Geoid VE200 & FTMS)

1. Allume ton **Geoid VE200** (ou tout home-trainer FTMS `0x1826`, capteur de puissance CPS `0x1818` ou ceinture cardio HRS `0x180D`).
2. Sur macOS, assure-toi que le plugin natif `VeloBleMacOS.bundle` est compilé (`./scripts/build_macos_ble.sh`) et autorise l'accès Bluetooth pour Unity / VELO dans *Réglages Système → Confidentialité et sécurité → Bluetooth*.
3. Dans l'écran d'appairage (`PairingScreenController`), clique sur **Scan**, puis sélectionne ton trainer. Le profil `DeviceQuirks.GeoidVE200` gère automatiquement la file séquentielle `0x2AD9`, le throttling 300 ms et la ré-acquisition du contrôle après micro-coupure.
4. Si tu utilises un capteur de puissance externe (pédales/manivelle CPS), active **Power Match** pour asservir automatiquement le trainer sur la mesure de tes pédales.

---

## 3. Importer tes parcours (`.gpx` / `.fit`) et Workouts (`.zwo` / `.mrc` / `.erg`)

- **Parcours** : place tes fichiers `.gpx` ou `.fit` dans `shared/routes/` (3 parcours de référence inclus : plat 10 km, col alpin 12 km, vallonné pavés/gravel 15 km). Le pipeline Map-to-3D met automatiquement en cache le `RoutePackage` localement (`RouteCache`).
- **Workouts** : place tes fichiers `.zwo`, `.mrc` ou `.erg` dans `shared/workouts/`. Pendant la séance, tu peux ajuster le biais FTP en direct (`±10 %`) ou mettre en pause/passer un bloc.

---

## 4. Export `.fit` & Synchronisation Strava

- Chaque sortie est enregistrée à **1 Hz** avec sauvegarde automatique de reprise après crash toutes les 60 s (`ActivityRecorder`).
- À la fin de la sortie, un fichier binaire Garmin **`.fit` Protocol 2.0** (avec CRC-16 vérifié) est généré par `FitActivityExporter`.
- Pour activer l'upload automatique vers **Strava**, renseigne `STRAVA_CLIENT_ID` et `STRAVA_CLIENT_SECRET` dans `.env` (voir `.env.example`).
