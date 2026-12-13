# Héberger ton propre serveur multijoueur VELO

Le serveur VELO (`velo-server`) est écrit en Rust, consomme **< 15 Mo de RAM**, tourne sur macOS, Linux, Windows (Docker) ou Raspberry Pi, et inclut automatiquement **6 RoboPacers permanents (1.5 → 4.5 W/kg)** dès le démarrage.

---

## Option 1 — Jouer entre amis sur le même Wi-Fi (0 configuration)

1. Double-clique sur **`host_server.command`** (ou lance `./host_server.sh` dans le Terminal).
2. Le Terminal affiche ton **IP Wi-Fi locale** (ex. `192.168.1.42`).
3. Dans l'app **VELO** (Mac ou Windows) :
   - Ouvre l'onglet **`MULTIJOUEUR`** (touche **`M`**).
   - **Toi (l'hôte)** : laisse `127.0.0.1` → clique sur **`REJOINDRE LA PARTIE ▶`**.
   - **Tes amis sur le même Wi-Fi** : entrent `192.168.1.42` → **`REJOINDRE LA PARTIE ▶`**.

---

## Option 2 — Jouer avec des amis à distance SANS toucher à ta Box (Recommandé : Tailscale gratuit)

1. Installe **[Tailscale](https://tailscale.com)** (gratuit, 1 minute) sur ton Mac/PC hôte et chez tes amis.
2. Lance **`host_server.command`** sur ton ordinateur.
3. Donne ton adresse IP Tailscale (`100.x.y.z`) à tes amis : ils la saisissent dans **`MULTIJOUEUR`** (`TCP 7778`, `UDP 7777`) → connexion chiffrée immédiate, zéro port à ouvrir !

---

## Option 3 — Ouvrir ton serveur sur Internet depuis ta Box (Free / Orange / SFR / Bouygues)

1. Lance **`host_server.command`** (il affiche ton **IP Publique Internet**).
2. Connecte-toi à l'interface de ta Box Internet (ex. `http://192.168.1.1` ou `http://mafreebox.freebox.fr`) → section **Redirection de ports (NAT/PAT)** :
   - **Port TCP `7778`** → vers l'IP locale de ton Mac/PC (`port 7778`)
   - **Port UDP `7777`** → vers l'IP locale de ton Mac/PC (`port 7777`)
3. Donne ton **IP Publique** à tes amis → ils la tapent dans **`MULTIJOUEUR`** et roulent avec toi !

---

## Option 4 — Héberger un serveur dédié 24/7 sur un VPS / Cloud (Docker en 30 secondes)

Fonctionne sur n'importe quel VPS Linux à 3–5 €/mois (Hetzner, OVH, Scaleway, Oracle Cloud Free Tier, DigitalOcean) ou NAS Synology :

```bash
# 1. Copie le dossier server-rust/ sur ton serveur (ou clone le repo)
cd server-rust

# 2. Lance le serveur en arrière-plan (redémarre automatiquement en cas de reboot)
VELO_ROUTE_ID=3 docker compose up -d --build

# 3. Vérifie les logs et les métriques
docker compose logs -f
curl http://localhost:9090/metrics
```

Ouvre les ports pare-feu **`7777/udp`** et **`7778/tcp`** sur le pare-feu du VPS : tous tes amis (Mac & Windows) n'ont plus qu'à entrer l'IP du VPS (ou un nom de domaine comme `velo.mondomaine.fr`) dans l'onglet **`MULTIJOUEUR`** !

### Changer le parcours du serveur
- `VELO_ROUTE_ID=1` → Flat Loop 10 km
- `VELO_ROUTE_ID=2` → Alpine Col 12 km
- `VELO_ROUTE_ID=3` → Hilly Cobbles & Gravel 15 km (défaut)
