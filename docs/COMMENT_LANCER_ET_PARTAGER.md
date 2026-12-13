# VELO — Guide de Lancement & Partage (macOS & Windows)

Ce dossier contient les applications finales prêtes à envoyer à tes amis sur **macOS** et **Windows**, ainsi que le kit d'hébergement du serveur multijoueur.

---

## 1. Installer & Lancer sur macOS (Apple Silicon)

### Option A — Via l'installeur `VELO-Installer.dmg` (recommandé pour envoyer à un ami)
1. Double-clique sur **`VELO-Installer.dmg`**.
2. Glisse l'icône **`VELO.app`** dans le dossier **`Applications`**.
3. **Première ouverture** (app non notarisée Apple) : fais **Clic-droit → Ouvrir** sur `VELO.app` (ou *Réglages Système → Confidentialité et sécurité → Ouvrir quand même*).
4. Autorise **Bluetooth** (pour connecter ton home-trainer) et **Réseau local** (pour le multijoueur & la télécommande téléphone).

### Option B — Lancer jeu + serveur ensemble depuis ce projet
- Double-clique sur **`start_velo.command`** (ou `./start_velo.sh` dans le Terminal).

---

## 2. Installer & Lancer sur Windows (64-bit)

1. Envoie le fichier **`VELO-Windows-x64.zip`** à ton ami.
2. Fais **Clic-droit → Extraire tout…** dans un dossier (ex. `C:\Jeux\VELO`).
3. Double-clique sur **`VELO.exe`**.
   - Si Windows SmartScreen affiche un avertissement bleu : clique sur **Informations complémentaires → Exécuter quand même**.
   - Autorise l'accès réseau dans le Pare-feu Windows (pour le multijoueur et le Companion mobile).

---

## 3. Première partie (Home-Trainer ou Mode Simulateur)

1. Au démarrage, l'écran **`CAPTEURS BLE`** s'ouvre :
   - **Avec un home-trainer (Geoid VE200, Wahoo, Tacx, Elite…)** : fais tourner les pédales 2 sec → clique sur **`SCANNER BLUETOOTH`** → clique sur **`CONNECTER`**.
   - **Sans home-trainer (pour tester au clavier)** : clique sur **`SIMULATEUR : OFF`** pour le passer sur **`ON`**, puis ajuste tes Watts avec les flèches **`↑` / `↓`**.
2. Ouvre **`PROFIL CYCLISTE`** (**`P`**) pour entrer ton vrai **poids (kg)**, ta **taille (cm)**, ta **FTP (W)** et la **difficulté trainer (`0–100 %`)**.
3. Choisis un parcours dans **`PARCOURS 3D`**, ou trace n'importe quelle route réelle dans **`CARTE 2D → 3D`** (**`K`**) → clique sur **`ROULER ▶`** !

---

## 4. Raccourcis clavier utiles en course

| Touche | Action |
| :---: | :--- |
| **`ESC`** | Ouvrir / Fermer le menu principal |
| **`C`** | Changer de caméra (6 vues dont **Guidon 1re personne**, Moto TV, Drone, Rétro) |
| **`G`** | Changer la météo / heure (Soleil, Brume, Coucher doré, Pluie, Nuit + phare) |
| **`V`** | Activer / Couper l'audio procédural (vent, roulement, roue libre) |
| **`K`** | Ouvrir la **Carte 2D → 3D** (tracer une route réelle en France/monde) |
| **`P`** | Ouvrir ton **Profil Cycliste** |
| **`B`** | Ouvrir les **Capteurs Bluetooth** |
| **`M`** | Rejoindre une partie **Multijoueur** |
| **`U`** | Demi-tour · **`R`** : Envoyer un **Ride On 👍** |
| **`F`** | Fin de sortie : Power Curve, Zones & **Export `.fit` en 1 clic** |
| **`T`** | Basculer Thème v1 Stylisé ↔ Thème v2 Photoréaliste |

---

## 5. Télécommande Smartphone (Companion Wi-Fi)
- Dans la barre du haut du menu VELO, clique sur **`📱 COMPANION QR`** et scanne le QR Code avec ton téléphone (sur le même Wi-Fi) pour poser ton smartphone sur le guidon !

---

## 6. Héberger & Rejoindre un Serveur Multijoueur
- Consulte **`HEBERGER_SERVEUR.md`** (ou lance **`host_server.command`** / `docker compose up -d` dans `server-rust/`).
- Dans le jeu : onglet **`MULTIJOUEUR`** (`M`) → entre l'IP du serveur → **`REJOINDRE LA PARTIE ▶`**.
