# Ruina Simple Co-op — Project Guide (Auto-Loaded)

## Project & Release Links
- **GitHub:** `https://github.com/bosszaza2547/LOR-Multiplayer-Mod` (branch: `main`)
- **Steam Workshop:** `https://steamcommunity.com/sharedfiles/filedetails/?id=3852003201` (`publishedfileid = 3852003201`, App ID `1256670`)
- **Detailed Release & SteamCMD Instructions:** Read `RELEASE.md` before any release, Git push, or Steam Workshop update.
- **Steam Workshop BBCode Description:** Saved in `WORKSHOP_DESCRIPTION.bbcode` (do not edit blindly).

## Build, Deploy & Workshop Rules
- **Build + Package Workshop:** Run `.\package_workshop.ps1` (outputs to `dist\Workshop\` with `-p:SkipModDeploy=true`).
- **Local Mod Deploy (for solo testing):** `.\deploy.ps1` deploys to `C:\Program Files (x86)\Steam\steamapps\common\Library Of Ruina\LibraryOfRuina_Data\Mods\RuinaSimpleCoop`.
- **Never enable both Local and Steam Workshop copies** at the same time in the LoR Mod launcher.
- **NEVER add `"description"` back to `workshop_upload.vdf`** — SteamCMD will overwrite the formatted BBCode description on the Steam Workshop page. Only update `"changenote"` (and `"title"` if bumping version).
- Let the user run `steamcmd.exe` manually in PowerShell (requires Steam login / Steam Guard).
