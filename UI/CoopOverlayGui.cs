using System;
using RuinaSimpleCoop.Config;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Lobby;
using RuinaSimpleCoop.Features.Loadout;
using RuinaSimpleCoop.Features.Roster;
using RuinaSimpleCoop.Network;
using RuinaSimpleCoop.Network.Steam;
using UnityEngine;

namespace RuinaSimpleCoop.UI
{
    public class CoopOverlayGui
    {
        private const int WindowId = 491023;
        private static readonly string[] TabNames = { "Lobby", "Solo Test", "Roster" };

        private Rect _windowRect = new Rect(40f, 40f, 470f, 540f);
        private int _activeTab;
        private Vector2 _lobbyScroll;
        private Vector2 _dummyScroll;
        private Vector2 _rosterScroll;

        private bool _inputsInitialized;
        private string _playerNameInput = "Player";
        private string _hostIpInput = "127.0.0.1";
        private string _portInput = "7777";
        private string _steamLobbyIdInput = "";

        public void Draw()
        {
            if (CoopSessionState.IsSpectatorMode && CoopSessionState.Role == CoopRole.Client)
            {
                GUI.depth = -900;
                GUI.Box(new Rect(Screen.width * 0.5f - 170f, 12f, 340f, 30f), "SPECTATOR MODE — Story-Locked Stage (Host Solo)");
            }

            if (!CoopSessionState.IsMenuOpen) return;

            EnsureInputsInitialized();

            GUI.depth = -1000;
            _windowRect = GUILayout.Window(
                WindowId,
                _windowRect,
                DrawWindowContents,
                "Ruina Simple Co-op (F6) — v1.0.3-beta");
        }

        private void EnsureInputsInitialized()
        {
            if (_inputsInitialized) return;
            var cfg = CoopSessionState.Config;
            if (cfg == null) return;

            _playerNameInput = cfg.PlayerName;
            _hostIpInput = cfg.LastHostIp;
            _portInput = cfg.DefaultPort.ToString();
            _inputsInitialized = true;
        }

        private void DrawWindowContents(int id)
        {
            var cfg = CoopSessionState.Config;
            if (cfg == null)
            {
                GUILayout.Label("Config not loaded.");
                GUI.DragWindow();
                return;
            }

            GUILayout.Space(2f);
            GUILayout.Label($"Role: {CoopSessionState.Role} | Units: {CoopSessionState.GetDesiredUnitCount()}/{CoopSessionState.MaxUnitsPerFloor} | ID: {CoopSessionState.LocalPlayerId}");

            _activeTab = GUILayout.Toolbar(_activeTab, TabNames, GUILayout.Height(26f));
            GUILayout.Space(6f);

            switch (_activeTab)
            {
                case 0:
                    DrawLobbyTab(cfg);
                    break;
                case 1:
                    DrawSoloTestTab();
                    break;
                case 2:
                    DrawRosterTab(cfg);
                    break;
            }

            GUILayout.FlexibleSpace();
            GUILayout.Space(4f);
            GUILayout.Label($"Status: {CoopSessionState.StatusMessage}");

            if (GUILayout.Button("Close (F6)", GUILayout.Height(24f)))
            {
                CoopSessionState.IsMenuOpen = false;
            }

            GUI.DragWindow(new Rect(0, 0, 10000, 24));
        }

        private void DrawLobbyTab(ModConfig cfg)
        {
            if (CoopSessionState.Role == CoopRole.Offline)
            {
                DrawOfflineConnectionPanel(cfg);
                return;
            }

            // Active Host or Client header
            GUILayout.BeginHorizontal();
            string transportInfo = CoopLobbyManager.ActiveTransportSummary;
            string header = CoopSessionState.Role == CoopRole.Host
                ? $"Hosting ({transportInfo}) | Snap v{CoopSessionState.SnapshotVersion}"
                : $"Connected to {CoopSessionState.ConnectedHostName} ({CoopLobbyManager.ActiveTransportMode}) | Snap v{CoopSessionState.SnapshotVersion}";
            GUILayout.Label(header);
            if (CoopSessionState.Role == CoopRole.Host && GUILayout.Button("Sync All", GUILayout.Width(68f), GUILayout.Height(24f)))
            {
                SharedInventoryService.HostBroadcastSnapshot("Host pushed manual inventory sync.");
            }
            if (GUILayout.Button(CoopSessionState.Role == CoopRole.Host ? "Close Lobby" : "Leave", GUILayout.Width(86f), GUILayout.Height(24f)))
            {
                CoopLobbyManager.Disconnect();
                return;
            }
            GUILayout.EndHorizontal();

            if (CoopSessionState.Role == CoopRole.Host && CoopLobbyManager.IsSteamHostActive)
            {
                ulong lobbyId = CoopLobbyManager.ActiveSteamLobbyId;
                GUILayout.BeginHorizontal("box");
                GUILayout.Label(lobbyId != 0UL ? $"Steam Lobby: {lobbyId}" : "Creating Steam Lobby...");
                GUI.enabled = lobbyId != 0UL;
                if (GUILayout.Button("Invite Friend", GUILayout.Width(96f), GUILayout.Height(22f)))
                {
                    CoopLobbyManager.InviteSteamFriend();
                }
                if (GUILayout.Button("Copy ID", GUILayout.Width(64f), GUILayout.Height(22f)))
                {
                    GUIUtility.systemCopyBuffer = lobbyId.ToString();
                    CoopSessionState.StatusMessage = $"Copied Steam Lobby ID: {lobbyId}";
                }
                GUI.enabled = true;
                GUILayout.EndHorizontal();
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                string saveBadge = CoopSessionState.IsClientSaveIsolated
                    ? "Save Isolation: ACTIVE (Local save protected)"
                    : "Save Isolation: Waiting for Host snapshot";
                GUILayout.Label($"Inventory: FCFS Shared | {saveBadge}");
            }
            else
            {
                GUILayout.Label("Inventory: FCFS Shared (First-Come, First-Served) | Ownership Lock: ON");
            }

            // Local Player Floor Affinity & Ready controls
            var local = CoopSessionState.GetLocalPlayer();
            if (local != null)
            {
                GUILayout.Space(6f);
                GUILayout.BeginHorizontal();
                GUILayout.Label("My Floor:", GUILayout.Width(68f));
                if (GUILayout.Button("<", GUILayout.Width(26f)))
                {
                    CycleLocalFloorAffinity(local.FloorAffinity, -1);
                }
                GUILayout.Label(CoopSessionState.FormatFloorAffinity(local.FloorAffinity), GUILayout.Width(120f));
                if (GUILayout.Button(">", GUILayout.Width(26f)))
                {
                    CycleLocalFloorAffinity(local.FloorAffinity, +1);
                }
                GUILayout.FlexibleSpace();
                Color prevReadyColor = GUI.color;
                GUI.color = local.IsReady ? new Color(0.28f, 0.92f, 0.40f) : new Color(0.95f, 0.34f, 0.34f);
                string readyLabel = local.IsReady ? "Ready: ON" : "Ready: OFF";
                if (GUILayout.Button(readyLabel, GUILayout.Width(96f), GUILayout.Height(24f)))
                {
                    CoopLobbyManager.SetLocalReady(!local.IsReady);
                }
                GUI.color = prevReadyColor;
                GUILayout.EndHorizontal();
            }

            // Players list
            GUILayout.Space(8f);
            GUILayout.Label($"Players ({CoopSessionState.Players.Count}) — Max {CoopSessionState.MaxUnitsPerFloor} Total Units:");
            _lobbyScroll = GUILayout.BeginScrollView(_lobbyScroll, GUILayout.Height(175f));

            bool isHost = CoopSessionState.Role == CoopRole.Host;
            bool canAddMoreUnits = CoopSessionState.Slots.Count < CoopSessionState.MaxUnitsPerFloor;

            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                var p = CoopSessionState.Players[i];
                GUILayout.BeginHorizontal("box");

                string tag = p.IsHost ? "[Host]" : (p.IsDummy ? "[Dummy]" : "[Client]");
                string ready = p.IsReady ? "READY" : "...";
                int units = 1 + p.ExtraAssistants;
                GUILayout.Label($"{p.PlayerName} {tag} | {ready} | {CoopSessionState.FormatFloorAffinity(p.FloorAffinity)} | {units}u");

                if (isHost)
                {
                    GUI.enabled = canAddMoreUnits;
                    if (GUILayout.Button("+Asst", GUILayout.Width(48f)))
                    {
                        CoopLobbyManager.HostModifyAssistant(p.PlayerId, +1);
                    }
                    GUI.enabled = p.ExtraAssistants > 0;
                    if (GUILayout.Button("-Asst", GUILayout.Width(46f)))
                    {
                        CoopLobbyManager.HostModifyAssistant(p.PlayerId, -1);
                    }
                    GUI.enabled = true;

                    if (!p.IsHost && GUILayout.Button("Kick", GUILayout.Width(42f)))
                    {
                        CoopLobbyManager.HostKickPlayer(p.PlayerId);
                        GUILayout.EndHorizontal();
                        break;
                    }
                }

                GUILayout.EndHorizontal();
            }

            GUILayout.Space(4f);
            GUILayout.Label("Formation Slots:");
            for (int i = 0; i < CoopSessionState.Slots.Count; i++)
            {
                var slot = CoopSessionState.Slots[i];
                GUILayout.Label($"  #{slot.SlotIndex}: {slot.OwnerPlayerName} ({CoopSessionState.FormatFloorAffinity(slot.SelectedFloorAffinity)})");
            }

            GUILayout.EndScrollView();
        }

        private void DrawOfflineConnectionPanel(ModConfig cfg)
        {
            GUILayout.Label("Player Profile:");
            GUILayout.BeginHorizontal();
            GUILayout.Label("Name:", GUILayout.Width(52f));
            _playerNameInput = GUILayout.TextField(_playerNameInput, 24);
            if (GUILayout.Button("Save", GUILayout.Width(60f)))
            {
                cfg.PlayerName = string.IsNullOrWhiteSpace(_playerNameInput) ? "Player" : _playerNameInput.Trim();
                _playerNameInput = cfg.PlayerName;
                cfg.Save();
                CoopSessionState.RebuildOfflineSlots();
                CoopSessionState.StatusMessage = $"Saved player name: {cfg.PlayerName}";
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);
            bool steamReady = SteamLobbyHelper.IsSteamReady;
            GUILayout.BeginVertical("box");
            string steamBadge = steamReady
                ? $"Steam P2P (No Radmin) — Ready ({SteamLobbyHelper.LocalSteamName})"
                : "Steam P2P — Steam Not Connected (Launch via Steam)";
            GUILayout.Label(steamBadge);

            GUI.enabled = steamReady;
            if (GUILayout.Button("Host via Steam (Friends Invite / Lobby ID)", GUILayout.Height(28f)))
            {
                SaveNameBeforeConnect(cfg);
                CoopLobbyManager.StartSteamHost();
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label("Lobby ID:", GUILayout.Width(62f));
            _steamLobbyIdInput = GUILayout.TextField(_steamLobbyIdInput, 32);
            if (GUILayout.Button("Join Steam", GUILayout.Width(86f), GUILayout.Height(24f)))
            {
                SaveNameBeforeConnect(cfg);
                string trimmed = (_steamLobbyIdInput ?? "").Trim();
                if (ulong.TryParse(trimmed, out ulong parsedLobbyId) && parsedLobbyId != 0UL)
                {
                    CoopLobbyManager.JoinSteamLobby(parsedLobbyId);
                }
                else
                {
                    CoopSessionState.StatusMessage = "Invalid Steam Lobby ID (paste the numeric ID from Host).";
                }
            }
            GUILayout.EndHorizontal();
            GUI.enabled = true;
            GUILayout.EndVertical();

            GUILayout.Space(8f);
            GUILayout.BeginVertical("box");
            GUILayout.Label("LAN / Radmin TCP (or 2-Window Solo Test 127.0.0.1):");
            GUILayout.BeginHorizontal();
            GUILayout.Label("Port:", GUILayout.Width(42f));
            _portInput = GUILayout.TextField(_portInput, 6, GUILayout.Width(72f));
            if (GUILayout.Button("Start TCP Host", GUILayout.Height(26f)))
            {
                SaveNameBeforeConnect(cfg);
                CoopLobbyManager.StartHost(ParsePort(_portInput, cfg.DefaultPort));
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("IP:", GUILayout.Width(42f));
            _hostIpInput = GUILayout.TextField(_hostIpInput, 64);
            GUILayout.Label(":", GUILayout.Width(10f));
            _portInput = GUILayout.TextField(_portInput, 6, GUILayout.Width(64f));
            if (GUILayout.Button("Join TCP", GUILayout.Width(78f), GUILayout.Height(24f)))
            {
                SaveNameBeforeConnect(cfg);
                CoopLobbyManager.JoinHost(_hostIpInput, ParsePort(_portInput, cfg.DefaultPort));
            }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            GUILayout.Space(6f);
            GUILayout.Label($"Profiles file: {ProfileStore.ProfilesPath}");
        }

        private void DrawSoloTestTab()
        {
            GUILayout.Label("Headless Dummy Client (Real TCP 127.0.0.1):");
            GUILayout.Label("Test Lobby sync, Ready, Floor Affinity, 5-unit cap, and coop_profiles.json solo.");
            GUILayout.Space(6f);

            GUILayout.BeginHorizontal();
            if (CoopSessionState.Role == CoopRole.Offline)
            {
                if (GUILayout.Button("Start Host + Spawn Dummy", GUILayout.Height(28f)))
                {
                    int port = ParsePort(_portInput, CoopSessionState.Config.DefaultPort);
                    CoopLobbyManager.StartHost(port);
                    if (CoopLobbyManager.IsHostRunning)
                    {
                        DummyClientManager.SpawnDummy(port);
                    }
                }
            }
            else if (CoopSessionState.Role == CoopRole.Host && CoopLobbyManager.ActiveTransportMode == CoopTransportMode.Tcp)
            {
                if (GUILayout.Button("+ Spawn Dummy Client", GUILayout.Height(28f)))
                {
                    DummyClientManager.SpawnDummy(CoopSessionState.ActivePort);
                }
                if (GUILayout.Button("Disconnect All", GUILayout.Width(115f), GUILayout.Height(28f)))
                {
                    DummyClientManager.DisconnectAll();
                }
            }
            else if (CoopSessionState.Role == CoopRole.Host)
            {
                GUILayout.Label("Dummy Clients require TCP Host mode (127.0.0.1).");
            }
            else
            {
                GUILayout.Label("Dummy Clients can only be spawned while Hosting.");
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);
            var dummies = DummyClientManager.ActiveDummies;
            GUILayout.Label($"Active Dummy Clients ({dummies.Count}):");

            _dummyScroll = GUILayout.BeginScrollView(_dummyScroll, GUILayout.Height(210f));
            if (dummies.Count == 0)
            {
                GUILayout.Label("  (No active dummy clients)");
            }
            else
            {
                for (int i = 0; i < dummies.Count; i++)
                {
                    var d = dummies[i];
                    GUILayout.BeginVertical("box");
                    GUILayout.Label($"{d.DummyName} ({d.DummyId}) — {d.Status}");
                    GUILayout.Label($"  Ready: {(d.IsReady ? "ON" : "OFF")} | Floor: {CoopSessionState.FormatFloorAffinity(d.FloorAffinity)}");
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("Toggle Ready", GUILayout.Height(22f)))
                    {
                        DummyClientManager.ToggleDummyReady(d.DummyId);
                    }
                    if (GUILayout.Button("Next Floor", GUILayout.Height(22f)))
                    {
                        DummyClientManager.CycleDummyFloorAffinity(d.DummyId);
                    }
                    if (GUILayout.Button("Equip (FCFS)", GUILayout.Height(22f)))
                    {
                        SharedInventoryService.DummyEquipFirstAvailableBook(d.DummyId);
                    }
                    if (GUILayout.Button("Drop", GUILayout.Width(54f), GUILayout.Height(22f)))
                    {
                        DummyClientManager.DisconnectDummy(d.DummyId);
                        GUILayout.EndHorizontal();
                        GUILayout.EndVertical();
                        break;
                    }
                    GUILayout.EndHorizontal();
                    GUILayout.EndVertical();
                }
            }
            GUILayout.EndScrollView();
        }

        private void DrawRosterTab(ModConfig cfg)
        {
            bool newRosterEnabled = GUILayout.Toggle(cfg.RosterOverrideEnabled, " Enable Floor Roster Override");
            if (newRosterEnabled != cfg.RosterOverrideEnabled)
            {
                cfg.RosterOverrideEnabled = newRosterEnabled;
                cfg.Save();
                if (newRosterEnabled)
                {
                    FloorRosterService.ApplyToAllOpenedFloors(CoopSessionState.GetDesiredUnitCount());
                }
            }

            bool newUnlockExclusive = GUILayout.Toggle(cfg.UnlockExclusivePages, " Unlock Exclusive Pages (Red Mist / Arbiter / Black Silence)");
            if (newUnlockExclusive != cfg.UnlockExclusivePages)
            {
                cfg.UnlockExclusivePages = newUnlockExclusive;
                cfg.Save();
                CoopSessionState.StatusMessage = newUnlockExclusive
                    ? "Exclusive Pages unlocked for all librarians."
                    : "Exclusive Page restrictions restored.";
            }

            if (CoopSessionState.Role != CoopRole.Client)
            {
                if (GUILayout.Button("Unlock Black Silence + Binah + Angela Pages", GUILayout.Height(26f)))
                {
                    ReplicaPagesService.GrantAllReplicaPages();
                }
            }

            GUILayout.Space(8f);
            GUILayout.Label($"Target Librarians Per Floor: {CoopSessionState.GetDesiredUnitCount()} / {CoopSessionState.MaxUnitsPerFloor}");

            if (CoopSessionState.Role == CoopRole.Offline)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("- Remove", GUILayout.Height(26f)))
                {
                    CoopSessionState.SetTargetUnitCount(CoopSessionState.GetDesiredUnitCount() - 1);
                    if (cfg.RosterOverrideEnabled)
                    {
                        FloorRosterService.ApplyToAllOpenedFloors(CoopSessionState.GetDesiredUnitCount());
                    }
                }
                if (GUILayout.Button("+ Add Assistant", GUILayout.Height(26f)))
                {
                    CoopSessionState.SetTargetUnitCount(CoopSessionState.GetDesiredUnitCount() + 1);
                    if (cfg.RosterOverrideEnabled)
                    {
                        FloorRosterService.ApplyToAllOpenedFloors(CoopSessionState.GetDesiredUnitCount());
                    }
                }
                GUILayout.EndHorizontal();
            }
            else
            {
                GUILayout.Label("  (Unit count is controlled by active Lobby players + Assistants)");
            }

            if (GUILayout.Button("Apply to All Opened Floors Now", GUILayout.Height(26f)))
            {
                FloorRosterService.ApplyToAllOpenedFloors(CoopSessionState.GetDesiredUnitCount());
            }

            GUILayout.Space(8f);
            GUILayout.Label("Opened Floors Status:");
            _rosterScroll = GUILayout.BeginScrollView(_rosterScroll, GUILayout.Height(140f));
            var floors = FloorRosterService.GetOpenedFloorsSafe();
            if (floors.Count == 0)
            {
                GUILayout.Label("  (Load a save to inspect floors)");
            }
            else
            {
                foreach (var floor in floors)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floor);
                    int total = rawUnits != null ? rawUnits.Count : 0;
                    int opened = floor.GetOpendUnitCount();
                    GUILayout.Label($"  • {floor.Sephirah}: {opened} active (created: {total})");
                }
            }
            GUILayout.EndScrollView();
        }

        private static void CycleLocalFloorAffinity(SephirahType current, int step)
        {
            var floors = CoopSessionState.SelectableFloors;
            int idx = Array.IndexOf(floors, current);
            if (idx < 0) idx = 0;
            int nextIdx = (idx + step + floors.Length) % floors.Length;
            CoopLobbyManager.SetLocalFloorAffinity(floors[nextIdx]);
        }

        private void SaveNameBeforeConnect(ModConfig cfg)
        {
            string clean = string.IsNullOrWhiteSpace(_playerNameInput) ? "Player" : _playerNameInput.Trim();
            if (cfg.PlayerName != clean)
            {
                cfg.PlayerName = clean;
                cfg.Save();
            }
        }

        private static int ParsePort(string text, int fallback)
        {
            if (int.TryParse(text, out int parsed) && parsed >= 1 && parsed <= 65535)
            {
                return parsed;
            }
            return fallback;
        }
    }
}
