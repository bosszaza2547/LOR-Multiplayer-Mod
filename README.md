# Ruina Simple Co-op (`v1.0.1-beta`)

A lightweight, **Host-Authoritative PvE Co-op** multiplayer mod for **Library of Ruina** supporting **1–5 Librarians** over **Steam P2P** (Valve SDR Relay & Steam Friends Invite) or **TCP** (LAN / Radmin VPN / local testing).

- **Steam Workshop:** https://steamcommunity.com/sharedfiles/filedetails/?id=3852003201
- Press **`F6`** in-game to open/close the Co-op overlay menu.

---

## ⚠️ Transparency & Vibe-Coded Disclaimer

> **This mod is 100% AI-generated ("vibe-coded") and is provided strictly AS IS with no guarantee of stability.**

- Expect edge-case bugs, desyncs, or quirks in complex modded receptions.
- Released under the **MIT License** — you are completely free to **fork, refactor, rewrite, fix, or build upon** this codebase for your own projects or a community continuation.

---

## ✨ Features & How It Works

### Core Capabilities
- **Host-Authoritative PvE Co-op (1–5 Librarians):** Every player controls their own main Librarian, and the Host can grant extra **Assistant** slots to any player up to the game's native 5-Librarian cap.
- **Two Network Transports:**
  - **Steam P2P (`SteamNetworkingSockets` SDR Relay):** Host creates a Steam Lobby, invites friends directly via Steam Overlay (`Invite Friend`) or shares the Lobby ID — no port forwarding or VPN required.
  - **TCP (LAN / Radmin VPN / Solo Testing):** Direct IP:Port connection (default `7777`) plus a built-in **Headless Dummy Client** (`127.0.0.1`) for solo testing.
- **Native Game UI:** Clients customize their own Librarian using Library of Ruina's vanilla Deck / Key Page / Appearance UI.
- **Built-in Replica Pages:** Includes unlocked Replica Key Pages & Combat Pages for *The Black Silence*, *Binah*, and *Angela* (with Angela's personal E.G.O passive) right inside the `F6 → Roster` tab — no external Workshop dependency required.

### Session Flow
1. **Lobby:** Host starts a Steam or TCP lobby; Clients join and pick their **Floor Affinity** (which Abnormality / E.G.O pool they draw from, gated by the Host's progression).
2. **Clean Save Snapshot (`iver=18`):** Host serializes and GZip-compresses their inventory and progression snapshot to Clients in memory.
3. **FCFS Shared Inventory:** All players draw from the Host's shared inventory on a **First-Come, First-Served** basis. Equipped Key Pages, Passive Sources, and the last copy of a Combat Page are ownership-locked so teammates cannot steal them (players can still move items between their own main Librarian and Assistant).
4. **Battle Sync:**
   - Synchronized **RNG Seed** (`UnityEngine.Random` + `RandomUtil`) and **Game Speed (1x / 2x)**.
   - Real-time **Card / Speed Dice / Target Line** sync (including mid-round hand changes like *Purple Tear* / instant pages) with ownership locks.
   - **Ready Indicator** for Clients while the **Host starts the turn** for everyone.
   - **Per-Player Abnormality & Personal E.G.O:** On Team Emotion Level Up (1→5), each player independently rolls and picks 1-of-3 Abnormality Pages from their chosen Floor Affinity and maintains their own personal E.G.O hand.
   - **Disconnect Takeover & Reconnect:** If a Client disconnects mid-battle, control immediately transfers to the Host so the reception never soft-locks; reconnecting restores control automatically after the reception ends.

---

## 💾 Save System & Profiles

- **Host Save (Authoritative):**
  - All story progress, burned books, and newly acquired Key Pages / Combat Pages are saved to the **Host's save file**.
  - When opening a lobby, the mod automatically writes `host_pre_lobby_backup_<pid>.json` and **restores the Host's original 0–4 floor loadouts** across all floors when the lobby closes.
- **Client Save Isolation (100% Protected):**
  - While connected as a Client, `SaveManager` writes are blocked and the Client's local save is backed up in memory.
  - Leaving the lobby restores the Client's original save completely untouched.
- **Co-op Profiles (`coop_profiles.json`):**
  - Stored on the Host side, keyed by `PlayerId`.
  - Remembers each player's main Librarian & Assistant setup: custom appearance, Battle Symbols, Appearance Projection skins, Key Page, Passives, and Deck.
- **Abnormality Blacklist (`banned_abno_pages.json`):**
  - Lets the Host filter out grief/team-kill Abnormality Pages (e.g., *Mountain of Corpses*) from the per-player selection pool.

---

## ⚠️ Caveats & Things to Watch Out For

- **Matching Mod Setup:** Host and all Clients **must** run the exact same version of `RuinaSimpleCoop` and the exact same set of extra Workshop mods.
- **Story-Locked Stages (Realizations / Black Silence / etc.):** Stages that strictly lock the Patron Librarian run as **Host Solo**, while Clients automatically enter **Spectator Mode** to watch live.
- **Do Not Force-Close the Host Mid-Lobby:** Always close the lobby cleanly via `F6` so the Host's pre-lobby floor loadouts are restored. If the Host crashes mid-session, simply **open and close a lobby once** after restarting to restore from `host_pre_lobby_backup_<pid>.json`.
- **Host Controls Progression:** Clients should not manually switch floors/menus, burn books, or send invitations — let the Host drive story scenes and stage entry.

---

## 🧩 Compatibility

- **Generally Compatible:**
  - Standard content mods adding new **Key Pages**, **Combat Pages**, or **Custom Workshop Skins** (skin IDs sync automatically when both players subscribe to the same Workshop skin, and fall back safely if missing locally), as long as every player has the same mods installed and enabled.
- **Known Risks / Likely Conflicts:**
  - **BaseMod** or other mods bundling a conflicting version of `0Harmony.dll`.
  - Mods that heavily patch `StageController`, `LevelUpUI` (Abnormality / E.G.O selection), `SaveManager`, or `UIBattleSettingPanel`.
  - Mods that expand the active Librarian count beyond **5** per floor.

---

## 🛠️ Building from Source

### Prerequisites
- .NET SDK (targets `net472` directly against `LibraryOfRuina_Data\Managed` — no external NuGet downloads required)
- Library of Ruina installed via Steam (default path configured in `RuinaSimpleCoop.csproj`; override with `-p:RuinaGameDir="..."` and `-p:HarmonyDllPath="..."` if needed)

### Build & Local Deploy
```powershell
$env:APPDATA = (Join-Path $PWD "obj\appdata")
dotnet build RuinaSimpleCoop.csproj -c Release -p:RestoreConfigFile=NuGet.Config -p:RestorePackagesPath=obj/packages
```
By default, building automatically copies the mod into `LibraryOfRuina_Data\Mods\RuinaSimpleCoop`. Pass `-p:SkipModDeploy=true` to build without auto-deploying, or run `.\deploy.ps1` manually.

### Package for Steam Workshop
```powershell
.\package_workshop.ps1
```
This creates a clean Workshop-ready folder in `dist\Workshop\` containing only the runtime files (`Assemblies/`, `Data/`, `StaticInfo/`, `Resource/`, `StageModInfo.xml`, and `preview.png` if present). You can upload it via **SteamCMD** using `workshop_upload.vdf` (configured for Friends-Only `"visibility" "1"` by default) or via the game's **Invitation Creator**.

### Project Structure
```text
├── Config/                  # ModConfig, ProfileStore (coop_profiles.json), BannedAbnoStore
├── Core/                    # ModInitializer, CoopSessionState, CoopRuntimeBehaviour
├── Data/                    # Built-in Replica Key Pages, Combat Pages, Passives XML
├── Features/
│   ├── Appearance/          # Custom appearance & loadout profile sync
│   ├── BattleSync/          # RNG/Speed, Card/Target, Round State, Turn & Control patches
│   ├── EmotionEgo/          # Per-player Abnormality & Personal E.G.O system
│   ├── Loadout/             # FCFS Shared Inventory & Unit Ownership locks
│   ├── Lobby/               # CoopLobbyManager & local DummyClientManager
│   ├── Roster/              # 1-5 Floor Roster override, Exclusive & Replica pages
│   ├── Save/                # Client Save Isolation, Host Save Snapshot & Pre-Lobby Backup
│   └── StageSync/           # Story & Battle entry sync + Spectator mode
├── Network/                 # Transport abstraction, TCP, Steam P2P (SDR), Packet codecs
├── Resource/ & StaticInfo/  # Artwork & static metadata for built-in Replica Pages
└── UI/                      # F6 Co-op Overlay, Battle HUD, Emotion Picker
```

---

## 🙏 Credits & References

- **Replica Pages Reference (Black Silence / Binah / Angela):** Inspired by and referencing [Workshop Item #3830829461](https://steamcommunity.com/sharedfiles/filedetails/?id=3830829461)
- **[Harmony (Lib.Harmony)](https://github.com/pardeike/Harmony):** Runtime IL patching
- **[Facepunch.Steamworks](https://github.com/Facepunch/Facepunch.Steamworks):** Steam Lobby & `SteamNetworkingSockets` P2P integration (bundled with Library of Ruina)
- **Project Moon:** Creators of *Library of Ruina*
