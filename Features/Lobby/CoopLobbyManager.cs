using System;
using System.Collections.Generic;
using RuinaSimpleCoop.Config;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Appearance;
using RuinaSimpleCoop.Features.BattleSync;
using RuinaSimpleCoop.Features.EmotionEgo;
using RuinaSimpleCoop.Features.Loadout;
using RuinaSimpleCoop.Features.Roster;
using RuinaSimpleCoop.Features.Save;
using RuinaSimpleCoop.Features.StageSync;
using RuinaSimpleCoop.Network;
using RuinaSimpleCoop.Network.Packets;
using RuinaSimpleCoop.Network.Steam;
using UnityEngine;

namespace RuinaSimpleCoop.Features.Lobby
{
    public static class CoopLobbyManager
    {
        private static ICoopHostTransport _hostServer;
        private static ICoopClientTransport _clientConn;
        private static ProfileStore _profileStore;
        private static bool _clientJoinAccepted;

        public static bool IsHostRunning => _hostServer != null && _hostServer.IsRunning;
        public static bool IsClientConnected => _clientConn != null && _clientConn.IsConnected;
        public static bool IsClientConnecting => _clientConn != null && _clientConn.IsConnecting;
        public static int SavedProfileCount => _profileStore != null ? _profileStore.Profiles.Count : 0;
        public static CoopTransportMode ActiveTransportMode =>
            _hostServer != null ? _hostServer.Mode : (_clientConn != null ? _clientConn.Mode : CoopTransportMode.Tcp);
        public static string ActiveTransportSummary =>
            _hostServer != null ? _hostServer.TransportSummary : (_clientConn != null ? _clientConn.TransportSummary : "");
        public static bool IsSteamHostActive => _hostServer is SteamHostTransport;
        public static ulong ActiveSteamLobbyId =>
            _hostServer is SteamHostTransport steamHost
                ? steamHost.LobbyId
                : (_clientConn is SteamClientTransport steamClient ? steamClient.TargetLobbyId : 0UL);

        public static void HostBroadcast(PacketType type, string jsonPayload)
        {
            _hostServer?.Broadcast(type, jsonPayload);
        }

        public static void HostSendTo(string connId, PacketType type, string jsonPayload)
        {
            if (string.IsNullOrEmpty(connId)) return;
            _hostServer?.SendTo(connId, type, jsonPayload);
        }

        public static void ClientSend(PacketType type, string jsonPayload)
        {
            if (_clientConn != null && _clientConn.IsConnected && _clientJoinAccepted)
            {
                _clientConn.Send(type, jsonPayload);
            }
        }

        public static void StartHost(int port)
        {
            Disconnect(silent: true);

            var cfg = CoopSessionState.Config;
            if (cfg != null)
            {
                cfg.DefaultPort = port;
                cfg.Save();
            }

            var tcpServer = new TcpHostServer();
            if (!tcpServer.Start(port, out string error))
            {
                CoopSessionState.Role = CoopRole.Offline;
                CoopSessionState.StatusMessage = $"Host failed: {error}";
                return;
            }

            _hostServer = tcpServer;
            CoopSessionState.ActivePort = port;
            InitializeHostLobbyState($"Hosting TCP Lobby on port {port}.");
        }

        public static void StartSteamHost()
        {
            Disconnect(silent: true);

            var cfg = CoopSessionState.Config;
            string hostName = cfg != null ? cfg.PlayerName : "Host";

            var steamServer = new SteamHostTransport();
            steamServer.OnLobbyCreated = lobbyId =>
            {
                if (CoopSessionState.Role == CoopRole.Host && _hostServer == steamServer)
                {
                    CoopSessionState.StatusMessage = $"Steam Lobby ready (ID: {lobbyId}). Use 'Invite Friend' or share ID.";
                }
            };
            steamServer.OnLobbyCreateFailed = err =>
            {
                if (CoopSessionState.Role == CoopRole.Host && _hostServer == steamServer)
                {
                    CoopSessionState.StatusMessage = $"Steam Lobby creation failed: {err}";
                }
            };

            if (!steamServer.Start(hostName, out string error))
            {
                CoopSessionState.Role = CoopRole.Offline;
                CoopSessionState.StatusMessage = $"Steam Host failed: {error}";
                return;
            }

            _hostServer = steamServer;
            InitializeHostLobbyState("Hosting via Steam P2P — creating Steam Lobby...");
        }

        public static void InviteSteamFriend()
        {
            if (!(_hostServer is SteamHostTransport steamHost) || steamHost.LobbyId == 0UL)
            {
                CoopSessionState.StatusMessage = "Steam Lobby is not ready yet.";
                return;
            }

            if (SteamLobbyHelper.TryOpenInviteOverlay(steamHost.LobbyId))
            {
                CoopSessionState.StatusMessage = "Opened Steam Friends Invite overlay.";
            }
            else
            {
                CoopSessionState.StatusMessage = "Could not open Steam Overlay. Copy the Lobby ID and send it to your friend instead.";
            }
        }

        private static void InitializeHostLobbyState(string initialStatus)
        {
            var cfg = CoopSessionState.Config;
            _profileStore = new ProfileStore();
            _profileStore.Load();

            CoopSessionState.Role = CoopRole.Host;
            CoopSessionState.ConnectedHostName = cfg != null ? cfg.PlayerName : "Host";

            PlayerLoadoutProfileService.ResetSessionState();
            HostLobbyBackupService.CaptureAndPrepareLobby();

            string hostId = CoopSessionState.LocalPlayerId;
            string hostName = CoopSessionState.ConnectedHostName;
            var hostProfile = _profileStore.GetOrCreate(hostId, hostName);
            SephirahType restoredFloor = (SephirahType)hostProfile.FloorAffinity;
            if (!CoopSessionState.IsValidFloorAffinity(restoredFloor))
            {
                restoredFloor = SephirahType.None;
            }

            int restoredExtras = Math.Max(0, Math.Min(CoopSessionState.MaxUnitsPerFloor - 1, hostProfile.ExtraAssistants));

            CoopSessionState.Players.Clear();
            CoopSessionState.Players.Add(new LobbyPlayerState
            {
                PlayerId = hostId,
                PlayerName = hostName,
                ConnectionId = null,
                IsHost = true,
                IsConnected = true,
                IsReady = false,
                IsDummy = false,
                FloorAffinity = restoredFloor,
                ExtraAssistants = restoredExtras
            });

            RebuildHostSlotsAndSync(initialStatus);
        }

        public static void JoinHost(string ip, int port)
        {
            Disconnect(silent: true);

            string cleanIp = string.IsNullOrWhiteSpace(ip) ? "127.0.0.1" : ip.Trim();
            var cfg = CoopSessionState.Config;
            if (cfg != null)
            {
                cfg.LastHostIp = cleanIp;
                cfg.DefaultPort = port;
                cfg.Save();
            }

            _clientJoinAccepted = false;
            CoopSessionState.Role = CoopRole.Client;
            CoopSessionState.ActivePort = port;
            CoopSessionState.Players.Clear();
            CoopSessionState.Slots.Clear();
            CoopSessionState.StatusMessage = $"Connecting to {cleanIp}:{port}...";

            var tcpClient = new TcpClientConnection();
            _clientConn = tcpClient;
            tcpClient.Connect(cleanIp, port);
        }

        public static void JoinSteamLobby(ulong lobbyId)
        {
            Disconnect(silent: true);

            _clientJoinAccepted = false;
            CoopSessionState.Role = CoopRole.Client;
            CoopSessionState.Players.Clear();
            CoopSessionState.Slots.Clear();
            CoopSessionState.StatusMessage = $"Joining Steam Lobby {lobbyId}...";

            var steamClient = new SteamClientTransport();
            _clientConn = steamClient;
            steamClient.ConnectToLobby(lobbyId);
        }

        public static void Disconnect(bool silent = false)
        {
            DummyClientManager.DisconnectAll();

            if (_hostServer != null)
            {
                try
                {
                    var notice = new DisconnectNoticePacket { Reason = "Host closed the lobby." };
                    _hostServer.Broadcast(PacketType.DisconnectNotice, JsonUtility.ToJson(notice));
                }
                catch { }

                _hostServer.Stop();
                _hostServer = null;
            }

            if (_clientConn != null)
            {
                _clientConn.Disconnect();
                _clientConn = null;
            }

            _clientJoinAccepted = false;
            bool wasHost = CoopSessionState.Role == CoopRole.Host;
            bool wasClient = CoopSessionState.Role == CoopRole.Client;
            if (wasHost)
            {
                PlayerLoadoutProfileService.HostSaveAllActivePlayerProfiles(_profileStore);
                PlayerLoadoutProfileService.ResetSessionState();
            }
            CoopSessionState.Role = CoopRole.Offline;
            CoopSessionState.AssignedPlayerId = "";
            CoopSessionState.IsSpectatorMode = false;
            CoopSessionState.IsWaitingForBattleEnd = false;
            CoopSessionState.ResetNetworkSyncGuard();
            BattleTurnSyncService.Reset();
            BattleRngAndSpeedService.Reset();
            PlayerAppearanceService.ClearClientCache();
            SharedInventoryService.ClearDeferredSnapshot();
            CoopSessionState.RebuildOfflineSlots();

            if (wasClient)
            {
                StageSyncService.CleanupClientBattlePrepareState(global::UI.UIController.Instance);
                SaveIsolationPatches.RestoreLocalBackup();
            }
            else if (wasHost)
            {
                bool restored = HostLobbyBackupService.RestoreHostPreLobbyState();
                if (!restored)
                {
                    PlayerAppearanceService.RestoreAllPatronDefaults();
                }
            }
            UnitOwnershipService.ClearAllOwnerNameTags();
            FloorRosterService.RestoreNativeFloorUnitCounts();

            if (!silent)
            {
                CoopSessionState.StatusMessage = "Disconnected. Back to Offline Mode.";
            }
        }

        public static void Shutdown()
        {
            Disconnect(silent: true);
        }

        public static void SetLocalFloorAffinity(SephirahType floor)
        {
            if (!CoopSessionState.IsValidFloorAffinity(floor)) return;

            if (CoopSessionState.Role == CoopRole.Host)
            {
                var local = CoopSessionState.GetLocalPlayer();
                if (local == null) return;
                local.FloorAffinity = floor;
                SavePlayerProfile(local);
                RebuildHostSlotsAndSync($"{local.PlayerName} selected floor: {CoopSessionState.FormatFloorAffinity(floor)}");
            }
            else if (CoopSessionState.Role == CoopRole.Client && IsClientConnected && _clientJoinAccepted)
            {
                var pkt = new FloorAffinityChangePacket
                {
                    PlayerId = CoopSessionState.LocalPlayerId,
                    FloorAffinity = (int)floor
                };
                _clientConn.Send(PacketType.FloorAffinityChange, JsonUtility.ToJson(pkt));
            }
        }

        public static void SetLocalReady(bool ready)
        {
            if (CoopSessionState.Role == CoopRole.Host)
            {
                var local = CoopSessionState.GetLocalPlayer();
                if (local == null) return;
                local.IsReady = ready;
                BroadcastLobbyState($"{local.PlayerName} is {(ready ? "Ready" : "Not Ready")}.");
            }
            else if (CoopSessionState.Role == CoopRole.Client && IsClientConnected && _clientJoinAccepted)
            {
                var pkt = new ReadyTogglePacket
                {
                    PlayerId = CoopSessionState.LocalPlayerId,
                    IsReady = ready
                };
                _clientConn.Send(PacketType.ReadyToggle, JsonUtility.ToJson(pkt));
            }
        }

        public static void HostModifyAssistant(string targetPlayerId, int delta)
        {
            if (CoopSessionState.Role != CoopRole.Host) return;
            if (delta == 0) return;

            var target = FindPlayerById(targetPlayerId);
            if (target == null) return;

            int currentTotal = CalculateTotalUnits();
            if (delta > 0)
            {
                if (currentTotal >= CoopSessionState.MaxUnitsPerFloor)
                {
                    CoopSessionState.StatusMessage = $"Cannot add assistant: max {CoopSessionState.MaxUnitsPerFloor} units reached.";
                    return;
                }
                target.ExtraAssistants += 1;
            }
            else
            {
                if (target.ExtraAssistants <= 0) return;
                PlayerLoadoutProfileService.HostSaveAndReleasePlayerSlots(_profileStore, target.PlayerId, onlyLastExtraAssistant: true);
                target.ExtraAssistants -= 1;
            }

            SavePlayerProfile(target);
            string action = delta > 0 ? "added 1 Assistant to" : "removed 1 Assistant from";
            RebuildHostSlotsAndSync($"Host {action} {target.PlayerName} (Total: {CalculateTotalUnits()}/{CoopSessionState.MaxUnitsPerFloor}).");
            SharedInventoryService.HostBroadcastSnapshot(null);
        }

        public static void HostKickPlayer(string targetPlayerId)
        {
            if (CoopSessionState.Role != CoopRole.Host || _hostServer == null) return;
            var target = FindPlayerById(targetPlayerId);
            if (target == null || target.IsHost) return;

            if (!string.IsNullOrEmpty(target.ConnectionId))
            {
                var notice = new DisconnectNoticePacket { Reason = "Kicked by Host." };
                _hostServer.SendTo(target.ConnectionId, PacketType.DisconnectNotice, JsonUtility.ToJson(notice));
                _hostServer.DisconnectClient(target.ConnectionId, "Kicked by Host");
            }

            PlayerLoadoutProfileService.HostSaveAndReleasePlayerSlots(_profileStore, target.PlayerId);
            CoopSessionState.Players.Remove(target);
            RebuildHostSlotsAndSync($"Kicked {target.PlayerName} from lobby.");
            SharedInventoryService.HostBroadcastSnapshot(null);
        }

        private static float _nextHostHeartbeatAt;

        public static void Tick()
        {
            SteamLobbyHelper.EnsureHooksRegistered();

            if (SteamLobbyHelper.TryDequeuePendingJoinLobby(out ulong invitedLobbyId))
            {
                JoinSteamLobby(invitedLobbyId);
            }

            if (_hostServer != null && _hostServer.IsRunning)
            {
                _hostServer.Tick();

                while (_hostServer.TryDequeueEvent(out var evt))
                {
                    HandleHostEvent(evt);
                }

                // Periodic lightweight heartbeat so force-closed / dead client sockets
                // are detected and removed from Host's lobby & BattleSetting within ~3 seconds.
                if (_hostServer.ConnectedPeerCount > 0 && Time.realtimeSinceStartup >= _nextHostHeartbeatAt)
                {
                    _nextHostHeartbeatAt = Time.realtimeSinceStartup + 3.0f;
                    _hostServer.Broadcast(PacketType.Ping, "{}");
                }
            }

            if (_clientConn != null)
            {
                _clientConn.Tick();

                while (_clientConn != null && _clientConn.TryDequeueEvent(out var evt))
                {
                    HandleClientEvent(evt);
                }

                SharedInventoryService.FlushDeferredSnapshotIfReady();
            }

            DummyClientManager.Tick();
            StageSyncService.Tick();
            PlayerLoadoutProfileService.TickFlushDirtyProfile();
        }

        private static void HandleHostEvent(ServerEvent evt)
        {
            switch (evt.Type)
            {
                case ServerEventType.ClientConnected:
                    Debug.Log($"[RuinaSimpleCoop] Incoming TCP peer {evt.ConnectionId} from {evt.RemoteEndPoint}");
                    break;

                case ServerEventType.PacketReceived:
                    HandleHostPacket(evt.ConnectionId, evt.Packet);
                    break;

                case ServerEventType.ClientDisconnected:
                    var leaving = FindPlayerByConnectionId(evt.ConnectionId);
                    if (leaving != null)
                    {
                        SavePlayerProfile(leaving);
                        if (BattleTurnSyncService.IsBattleActive && !leaving.IsWaitingForBattleEnd)
                        {
                            // Mid-battle Disconnect Takeover: keep slot intact & hand control to Host immediately
                            leaving.ConnectionId = null;
                            leaving.IsConnected = false;
                            leaving.IsBattleReady = false;
                            leaving.IsTakenOverByHost = true;
                            leaving.IsWaitingForBattleEnd = false;
                            PerPlayerEmotionService.HostHandlePlayerDisconnected(leaving.PlayerId);
                            BroadcastLobbyState($"{leaving.PlayerName} disconnected mid-battle — Host took over their units!");
                        }
                        else
                        {
                            PlayerLoadoutProfileService.HostSaveAndReleasePlayerSlots(_profileStore, leaving.PlayerId);
                            CoopSessionState.Players.Remove(leaving);
                            RebuildHostSlotsAndSync($"{leaving.PlayerName} disconnected ({evt.Reason}).");
                            SharedInventoryService.HostBroadcastSnapshot(null);
                        }
                    }
                    break;
            }
        }

        private static void HandleHostPacket(string connId, NetPacket packet)
        {
            if (packet == null) return;

            switch (packet.Type)
            {
                case PacketType.JoinRequest:
                    HandleHostJoinRequest(connId, packet.JsonPayload);
                    break;

                case PacketType.FloorAffinityChange:
                    HandleHostFloorAffinity(connId, packet.JsonPayload);
                    break;

                case PacketType.ReadyToggle:
                    HandleHostReadyToggle(connId, packet.JsonPayload);
                    break;

                case PacketType.Ping:
                    _hostServer?.SendTo(connId, PacketType.Pong, "{}");
                    break;

                case PacketType.EquipBookRequest:
                {
                    var sender = FindPlayerByConnectionId(connId);
                    var req = JsonUtility.FromJson<EquipBookRequestPacket>(packet.JsonPayload);
                    SharedInventoryService.HostHandleEquipBook(connId, sender, req);
                    break;
                }

                case PacketType.AddCardRequest:
                {
                    var sender = FindPlayerByConnectionId(connId);
                    var req = JsonUtility.FromJson<AddCardRequestPacket>(packet.JsonPayload);
                    SharedInventoryService.HostHandleAddCard(connId, sender, req);
                    break;
                }

                case PacketType.RemoveCardRequest:
                {
                    var sender = FindPlayerByConnectionId(connId);
                    var req = JsonUtility.FromJson<RemoveCardRequestPacket>(packet.JsonPayload);
                    SharedInventoryService.HostHandleRemoveCard(connId, sender, req);
                    break;
                }

                case PacketType.EmptyDeckRequest:
                {
                    var sender = FindPlayerByConnectionId(connId);
                    var req = JsonUtility.FromJson<EmptyDeckRequestPacket>(packet.JsonPayload);
                    SharedInventoryService.HostHandleEmptyDeck(connId, sender, req);
                    break;
                }

                case PacketType.PassiveSyncRequest:
                {
                    var sender = FindPlayerByConnectionId(connId);
                    var req = JsonUtility.FromJson<PassiveSyncRequestPacket>(packet.JsonPayload);
                    SharedInventoryService.HostHandlePassiveSync(connId, sender, req);
                    break;
                }

                case PacketType.BattleCardActionRequest:
                {
                    var sender = FindPlayerByConnectionId(connId);
                    var req = JsonUtility.FromJson<BattleCardActionPacket>(packet.JsonPayload);
                    BattleCardSyncService.HostHandleCardActionRequest(connId, sender, req);
                    break;
                }

                case PacketType.BattleReadyToggle:
                {
                    var sender = FindPlayerByConnectionId(connId);
                    var req = JsonUtility.FromJson<BattleReadyTogglePacket>(packet.JsonPayload);
                    BattleTurnSyncService.HostHandleBattleReadyToggle(sender, req);
                    break;
                }

                case PacketType.AppearanceSyncRequest:
                {
                    var sender = FindPlayerByConnectionId(connId);
                    var req = PacketSerializer.Deserialize<AppearanceSyncPacket>(packet.JsonPayload);
                    PlayerAppearanceService.HostHandleAppearanceSyncRequest(sender, req);
                    break;
                }

                case PacketType.BattleSymbolSyncRequest:
                {
                    var sender = FindPlayerByConnectionId(connId);
                    var req = JsonUtility.FromJson<BattleSymbolSyncRequestPacket>(packet.JsonPayload);
                    PlayerLoadoutProfileService.HostHandleBattleSymbolSync(connId, sender, req, _profileStore);
                    break;
                }

                case PacketType.EmotionChoiceSubmit:
                {
                    var sender = FindPlayerByConnectionId(connId);
                    var req = JsonUtility.FromJson<EmotionChoiceSubmitPacket>(packet.JsonPayload);
                    PerPlayerEmotionService.HostHandleChoiceSubmit(sender, req);
                    break;
                }

                case PacketType.RequestFullSnapshot:
                {
                    SharedInventoryService.HostHandleFullSnapshotRequest(connId);
                    break;
                }

                case PacketType.BattleSceneReady:
                {
                    var sender = FindPlayerByConnectionId(connId);
                    var req = JsonUtility.FromJson<BattleSceneReadyPacket>(packet.JsonPayload);
                    BattleTurnSyncService.HostHandleClientSceneReady(sender, req);
                    break;
                }
            }
        }

        private static void HandleHostJoinRequest(string connId, string json)
        {
            var req = JsonUtility.FromJson<JoinRequestPacket>(json);
            if (req == null)
            {
                RejectJoin(connId, "Malformed JoinRequest.");
                return;
            }

            if (req.ProtocolVersion != ProtocolConstants.ProtocolVersion)
            {
                RejectJoin(connId, $"Protocol mismatch (Host: {ProtocolConstants.ProtocolVersion}, Client: {req.ProtocolVersion}).");
                return;
            }

            string playerId = string.IsNullOrWhiteSpace(req.PlayerId)
                ? "p_" + Guid.NewGuid().ToString("N").Substring(0, 10)
                : req.PlayerId.Trim();
            string playerName = string.IsNullOrWhiteSpace(req.PlayerName) ? "Guest" : req.PlayerName.Trim();

            // Mid-battle Reconnect: keep existing battle slots untouched and restore control after battle ends
            bool inBattle = BattleTurnSyncService.IsBattleActive;
            var duplicate = FindPlayerById(playerId);
            if (duplicate != null)
            {
                if (duplicate.IsHost)
                {
                    // Same-machine testing or ID collision: derive a STABLE ID from playerName
                    // so rejoining local test clients keep their saved coop_profiles.json profile across reconnects.
                    string safeTag = SanitizeIdSegment(playerName);
                    string candidate = $"{playerId}_local_{safeTag}";
                    int suffix = 2;
                    while (FindPlayerById(candidate) != null)
                    {
                        candidate = $"{playerId}_local_{safeTag}_{suffix++}";
                    }
                    playerId = candidate;
                }
                else if (inBattle)
                {
                    if (!string.IsNullOrEmpty(duplicate.ConnectionId))
                    {
                        _hostServer?.DisconnectClient(duplicate.ConnectionId, "Reconnected from another session");
                    }

                    duplicate.ConnectionId = connId;
                    duplicate.PlayerName = playerName;
                    duplicate.IsConnected = true;
                    duplicate.IsWaitingForBattleEnd = true;
                    // Keep duplicate.IsTakenOverByHost = true until battle finishes

                    var reconnectAccepted = new JoinAcceptedPacket
                    {
                        AssignedPlayerId = playerId,
                        HostName = CoopSessionState.ConnectedHostName,
                        Message = $"Reconnected to {CoopSessionState.ConnectedHostName}'s lobby (waiting for current battle to end)."
                    };
                    _hostServer?.SendTo(connId, PacketType.JoinAccepted, JsonUtility.ToJson(reconnectAccepted));

                    var stateNotice = new BattleStateNoticePacket
                    {
                        InBattle = true,
                        WaitingForBattleEnd = true,
                        Notice = "Reconnected! Waiting for battle to end — your units will be restored automatically."
                    };
                    _hostServer?.SendTo(connId, PacketType.BattleStateNotice, JsonUtility.ToJson(stateNotice));

                    BroadcastLobbyState($"{playerName} reconnected (waiting for battle end to restore units).");
                    return;
                }
                else
                {
                    if (!string.IsNullOrEmpty(duplicate.ConnectionId))
                    {
                        _hostServer?.DisconnectClient(duplicate.ConnectionId, "Reconnected from another session");
                    }
                    CoopSessionState.Players.Remove(duplicate);
                }
            }

            if (CoopSessionState.Players.Count >= CoopSessionState.MaxUnitsPerFloor)
            {
                RejectJoin(connId, $"Lobby is full (max {CoopSessionState.MaxUnitsPerFloor} players).");
                return;
            }

            // Ensure room for at least 1 main unit by trimming extra assistants if needed
            while (CalculateTotalUnits() >= CoopSessionState.MaxUnitsPerFloor)
            {
                if (!TrimOneExtraAssistant())
                {
                    RejectJoin(connId, $"Lobby unit cap ({CoopSessionState.MaxUnitsPerFloor}) reached.");
                    return;
                }
            }

            var profile = _profileStore?.GetOrCreate(playerId, playerName);
            SephirahType restoredFloor = profile != null ? (SephirahType)profile.FloorAffinity : SephirahType.None;
            if (!CoopSessionState.IsValidFloorAffinity(restoredFloor))
            {
                restoredFloor = SephirahType.None;
            }

            int availableForExtras = Math.Max(0, CoopSessionState.MaxUnitsPerFloor - (CalculateTotalUnits() + 1));
            int restoredExtras = profile != null ? Math.Max(0, Math.Min(availableForExtras, profile.ExtraAssistants)) : 0;

            var newPlayer = new LobbyPlayerState
            {
                PlayerId = playerId,
                PlayerName = playerName,
                ConnectionId = connId,
                IsHost = false,
                IsConnected = true,
                IsReady = false,
                IsBattleReady = false,
                IsTakenOverByHost = inBattle,
                IsWaitingForBattleEnd = inBattle,
                IsDummy = req.IsDummy,
                FloorAffinity = restoredFloor,
                ExtraAssistants = restoredExtras
            };

            CoopSessionState.Players.Add(newPlayer);
            SavePlayerProfile(newPlayer);

            var accepted = new JoinAcceptedPacket
            {
                AssignedPlayerId = playerId,
                HostName = CoopSessionState.ConnectedHostName,
                Message = inBattle
                    ? $"Joined {CoopSessionState.ConnectedHostName}'s lobby (waiting for current battle to end)."
                    : $"Joined {CoopSessionState.ConnectedHostName}'s lobby."
            };
            _hostServer?.SendTo(connId, PacketType.JoinAccepted, JsonUtility.ToJson(accepted));

            if (inBattle)
            {
                var stateNotice = new BattleStateNoticePacket
                {
                    InBattle = true,
                    WaitingForBattleEnd = true,
                    Notice = "Joined mid-battle! Waiting for Host's current battle to finish..."
                };
                _hostServer?.SendTo(connId, PacketType.BattleStateNotice, JsonUtility.ToJson(stateNotice));
                BroadcastLobbyState($"{playerName} joined lobby (waiting for battle end).");
                return;
            }

            RebuildHostSlotsAndSync($"{playerName} joined the lobby.");

            // Send Host's shared inventory & floor snapshot to real clients
            if (!req.IsDummy)
            {
                SharedInventoryService.HostBroadcastSnapshot($"Synced Host inventory ({CoopSessionState.ConnectedHostName}).", connId);
                PlayerAppearanceService.HostBroadcastAllSavedAppearances(_profileStore, connId);
                // If Host is already on BattleSetting, bring the newly joined Client into BattleSetting immediately
                StageSyncService.HostSyncCurrentBattleSettingToNewClient(connId);
            }
        }

        private static void HandleHostFloorAffinity(string connId, string json)
        {
            var sender = FindPlayerByConnectionId(connId);
            if (sender == null) return;

            var pkt = JsonUtility.FromJson<FloorAffinityChangePacket>(json);
            if (pkt == null) return;

            SephirahType floor = (SephirahType)pkt.FloorAffinity;
            if (!CoopSessionState.IsValidFloorAffinity(floor)) return;

            sender.FloorAffinity = floor;
            SavePlayerProfile(sender);
            RebuildHostSlotsAndSync($"{sender.PlayerName} selected floor: {CoopSessionState.FormatFloorAffinity(floor)}");
        }

        private static void HandleHostReadyToggle(string connId, string json)
        {
            var sender = FindPlayerByConnectionId(connId);
            if (sender == null) return;

            var pkt = JsonUtility.FromJson<ReadyTogglePacket>(json);
            if (pkt == null) return;

            sender.IsReady = pkt.IsReady;
            BroadcastLobbyState($"{sender.PlayerName} is {(sender.IsReady ? "Ready" : "Not Ready")}.");
        }

        private static void RejectJoin(string connId, string reason)
        {
            var rejected = new JoinRejectedPacket { Reason = reason };
            _hostServer?.SendTo(connId, PacketType.JoinRejected, JsonUtility.ToJson(rejected));
            _hostServer?.DisconnectClient(connId, reason);
        }

        private static void HandleClientEvent(ClientEvent evt)
        {
            switch (evt.Type)
            {
                case ClientEventType.Connected:
                {
                    var cfg = CoopSessionState.Config;
                    var req = new JoinRequestPacket
                    {
                        PlayerId = CoopSessionState.LocalPlayerId,
                        PlayerName = cfg != null ? cfg.PlayerName : "Player",
                        ProtocolVersion = ProtocolConstants.ProtocolVersion,
                        IsDummy = false
                    };
                    _clientConn?.Send(PacketType.JoinRequest, JsonUtility.ToJson(req));
                    CoopSessionState.StatusMessage = "Connected. Waiting for Host approval...";
                    break;
                }

                case ClientEventType.ConnectFailed:
                    _clientConn = null;
                    CoopSessionState.Role = CoopRole.Offline;
                    CoopSessionState.RebuildOfflineSlots();
                    CoopSessionState.StatusMessage = $"Connect failed: {evt.Message}";
                    break;

                case ClientEventType.Disconnected:
                    _clientConn = null;
                    _clientJoinAccepted = false;
                    CoopSessionState.Role = CoopRole.Offline;
                    CoopSessionState.AssignedPlayerId = "";
                    CoopSessionState.IsSpectatorMode = false;
                    CoopSessionState.IsWaitingForBattleEnd = false;
                    BattleTurnSyncService.Reset();
                    BattleRngAndSpeedService.Reset();
                    PlayerAppearanceService.ClearClientCache();
                    SharedInventoryService.ClearDeferredSnapshot();
                    CoopSessionState.RebuildOfflineSlots();
                    StageSyncService.CleanupClientBattlePrepareState(global::UI.UIController.Instance);
                    SaveIsolationPatches.RestoreLocalBackup();
                    UnitOwnershipService.ClearAllOwnerNameTags();
                    FloorRosterService.RestoreNativeFloorUnitCounts();
                    CoopSessionState.StatusMessage = $"Disconnected: {evt.Message}";
                    break;

                case ClientEventType.PacketReceived:
                    HandleClientPacket(evt.Packet);
                    break;
            }
        }

        private static void HandleClientPacket(NetPacket packet)
        {
            if (packet == null) return;

            switch (packet.Type)
            {
                case PacketType.JoinAccepted:
                {
                    // Capture Client's untouched single-player save BEFORE any LobbyState / AppearanceSyncBroadcast
                    // or HostStateSnapshot modifies LibraryModel in memory!
                    SaveIsolationPatches.EnsureLocalBackup();

                    var accepted = JsonUtility.FromJson<JoinAcceptedPacket>(packet.JsonPayload);
                    _clientJoinAccepted = true;
                    if (accepted != null)
                    {
                        if (!string.IsNullOrEmpty(accepted.AssignedPlayerId))
                        {
                            CoopSessionState.AssignedPlayerId = accepted.AssignedPlayerId;
                        }
                        CoopSessionState.ConnectedHostName = accepted.HostName ?? "";
                        CoopSessionState.StatusMessage = accepted.Message ?? "Joined lobby.";
                    }
                    break;
                }

                case PacketType.JoinRejected:
                {
                    var rejected = JsonUtility.FromJson<JoinRejectedPacket>(packet.JsonPayload);
                    string reason = rejected != null ? rejected.Reason : "Join rejected.";
                    Disconnect(silent: true);
                    CoopSessionState.StatusMessage = $"Join rejected: {reason}";
                    break;
                }

                case PacketType.LobbyState:
                {
                    var state = PacketSerializer.Deserialize<LobbyStatePacket>(packet.JsonPayload);
                    CoopSessionState.ApplyLobbyState(state);
                    if (CoopSessionState.Config != null && CoopSessionState.Config.RosterOverrideEnabled)
                    {
                        FloorRosterService.EnsureAllOpenedFloorsUnitCountSilent(CoopSessionState.GetDesiredUnitCount());
                    }
                    if (!FloorRosterService.IsModalEditorOpen())
                    {
                        UnitOwnershipService.ApplyOwnerNameTags();
                        FloorRosterService.RefreshActiveRosterUi();
                    }
                    break;
                }

                case PacketType.HostStateSnapshot:
                {
                    var snap = JsonUtility.FromJson<HostStateSnapshotPacket>(packet.JsonPayload);
                    SharedInventoryService.ClientHandleSnapshot(snap);
                    break;
                }

                case PacketType.LoadoutDeltaSync:
                {
                    var delta = PacketSerializer.Deserialize<LoadoutDeltaPacket>(packet.JsonPayload);
                    LoadoutDeltaService.ClientHandleLoadoutDelta(delta);
                    break;
                }

                case PacketType.LoadoutActionResult:
                {
                    var res = JsonUtility.FromJson<LoadoutActionResultPacket>(packet.JsonPayload);
                    SharedInventoryService.ClientHandleLoadoutResult(res);
                    break;
                }

                case PacketType.StoryOpenSync:
                {
                    var story = JsonUtility.FromJson<StoryOpenSyncPacket>(packet.JsonPayload);
                    StageSyncService.ClientHandleStoryOpen(story);
                    break;
                }

                case PacketType.StoryEndSync:
                {
                    var end = JsonUtility.FromJson<StoryEndSyncPacket>(packet.JsonPayload);
                    StageSyncService.ClientHandleStoryEnd(end);
                    break;
                }

                case PacketType.StagePrepareSync:
                {
                    var prep = JsonUtility.FromJson<StagePrepareSyncPacket>(packet.JsonPayload);
                    StageSyncService.ClientHandleStagePrepare(prep);
                    break;
                }

                case PacketType.StageStartBattleSync:
                {
                    var start = JsonUtility.FromJson<StageStartBattleSyncPacket>(packet.JsonPayload);
                    StageSyncService.ClientHandleStageStartBattle(start);
                    break;
                }

                case PacketType.StageFloorSync:
                {
                    var floor = JsonUtility.FromJson<StageFloorSyncPacket>(packet.JsonPayload);
                    StageSyncService.ClientHandleStageFloor(floor);
                    break;
                }

                case PacketType.StageLeavePrepareSync:
                {
                    StageSyncService.ClientHandleStageLeavePrepare();
                    break;
                }

                case PacketType.StageToggleSync:
                {
                    var toggle = JsonUtility.FromJson<StageToggleSyncPacket>(packet.JsonPayload);
                    StageSyncService.ClientHandleStageToggleSync(toggle);
                    break;
                }

                case PacketType.BattleRollDiceSync:
                {
                    var roll = JsonUtility.FromJson<BattleRollDiceSyncPacket>(packet.JsonPayload);
                    BattleTurnSyncService.ClientReceiveRollDiceAction(roll);
                    break;
                }

                case PacketType.BattleRoundStateSync:
                {
                    var roundState = PacketSerializer.Deserialize<BattleRoundStateSyncPacket>(packet.JsonPayload);
                    BattleRoundStateSyncService.ClientReceiveRoundState(roundState);
                    break;
                }

                case PacketType.AppearanceSyncBroadcast:
                {
                    SaveIsolationPatches.EnsureLocalBackup();
                    var batch = PacketSerializer.Deserialize<AppearanceBatchSyncPacket>(packet.JsonPayload);
                    PlayerAppearanceService.ClientHandleAppearanceBatch(batch);
                    break;
                }

                case PacketType.BattleRngSeedSync:
                {
                    var seed = JsonUtility.FromJson<BattleRngSeedSyncPacket>(packet.JsonPayload);
                    BattleRngAndSpeedService.ClientReceiveSeed(seed);
                    if (seed != null && seed.SeedPhase == BattleSeedPhase.RoundStart)
                    {
                        PerPlayerEmotionService.ClientNotifyHostAdvancedToRound(seed.RoundTurn);
                    }
                    break;
                }

                case PacketType.BattleSpeedSync:
                {
                    var speed = JsonUtility.FromJson<BattleSpeedSyncPacket>(packet.JsonPayload);
                    BattleRngAndSpeedService.ClientHandleTimeLevel(speed);
                    break;
                }

                case PacketType.BattleCardActionSync:
                {
                    var act = JsonUtility.FromJson<BattleCardActionPacket>(packet.JsonPayload);
                    BattleCardSyncService.ClientHandleCardActionSync(act);
                    break;
                }

                case PacketType.BattleTurnStartSync:
                {
                    var turn = PacketSerializer.Deserialize<BattleTurnStartSyncPacket>(packet.JsonPayload);
                    BattleTurnSyncService.ClientReceiveTurnStart(turn);
                    break;
                }

                case PacketType.BattleStateNotice:
                {
                    var notice = JsonUtility.FromJson<BattleStateNoticePacket>(packet.JsonPayload);
                    BattleTurnSyncService.ClientHandleBattleStateNotice(notice);
                    break;
                }

                case PacketType.BattleActionQueueSync:
                {
                    var queuePkt = PacketSerializer.Deserialize<BattleActionQueueSyncPacket>(packet.JsonPayload);
                    BattleActionQueueSyncService.ClientReceiveActionQueue(queuePkt);
                    break;
                }

                case PacketType.BattleDiceRollStreamSync:
                {
                    var dicePkt = JsonUtility.FromJson<BattleDiceRollStreamSyncPacket>(packet.JsonPayload);
                    BattleCombatDiceStreamService.ClientReceiveDiceRoll(dicePkt);
                    break;
                }

                case PacketType.BattlePostActionSync:
                {
                    var postPkt = PacketSerializer.Deserialize<BattlePostActionSyncPacket>(packet.JsonPayload);
                    BattlePostActionSyncService.ClientReceivePostAction(postPkt);
                    break;
                }

                case PacketType.EmotionOfferBatch:
                {
                    var batch = PacketSerializer.Deserialize<EmotionOfferBatchPacket>(packet.JsonPayload);
                    PerPlayerEmotionService.ClientHandleOfferBatch(batch);
                    break;
                }

                case PacketType.EmotionStatusUpdate:
                {
                    var status = PacketSerializer.Deserialize<EmotionStatusUpdatePacket>(packet.JsonPayload);
                    PerPlayerEmotionService.ClientHandleStatusUpdate(status);
                    break;
                }

                case PacketType.EmotionApplyBatch:
                {
                    var apply = PacketSerializer.Deserialize<EmotionApplyBatchPacket>(packet.JsonPayload);
                    PerPlayerEmotionService.ClientHandleApplyBatch(apply);
                    break;
                }

                case PacketType.DisconnectNotice:
                {
                    var notice = JsonUtility.FromJson<DisconnectNoticePacket>(packet.JsonPayload);
                    string reason = notice != null ? notice.Reason : "Disconnected by Host.";
                    Disconnect(silent: true);
                    CoopSessionState.StatusMessage = reason;
                    break;
                }
            }
        }

        private static void RebuildHostSlotsAndSync(string notice)
        {
            CoopSessionState.Slots.Clear();

            int slotIndex = 0;

            // Pass 1: Each player's main unit (Host is always index 0 / Patron)
            for (int i = 0; i < CoopSessionState.Players.Count && slotIndex < CoopSessionState.MaxUnitsPerFloor; i++)
            {
                var p = CoopSessionState.Players[i];
                CoopSessionState.Slots.Add(new CoopUnitSlot
                {
                    SlotIndex = slotIndex++,
                    OwnerPlayerId = p.PlayerId,
                    OwnerPlayerName = p.IsHost ? $"{p.PlayerName} (Patron)" : p.PlayerName,
                    SelectedFloorAffinity = p.FloorAffinity,
                    IsExtraAssistant = false
                });
            }

            // Pass 2: Extra Assistants granted by Host
            for (int i = 0; i < CoopSessionState.Players.Count && slotIndex < CoopSessionState.MaxUnitsPerFloor; i++)
            {
                var p = CoopSessionState.Players[i];
                for (int a = 0; a < p.ExtraAssistants && slotIndex < CoopSessionState.MaxUnitsPerFloor; a++)
                {
                    CoopSessionState.Slots.Add(new CoopUnitSlot
                    {
                        SlotIndex = slotIndex++,
                        OwnerPlayerId = p.PlayerId,
                        OwnerPlayerName = $"{p.PlayerName} (Assistant #{a + 1})",
                        SelectedFloorAffinity = p.FloorAffinity,
                        IsExtraAssistant = true
                    });
                }
            }

            if (CoopSessionState.Config != null && CoopSessionState.Config.RosterOverrideEnabled)
            {
                FloorRosterService.ApplyToAllOpenedFloors(CoopSessionState.GetDesiredUnitCount());
            }

            PlayerLoadoutProfileService.HostSyncAllSlotProfiles(_profileStore);
            UnitOwnershipService.ApplyOwnerNameTags();
            BroadcastLobbyState(notice);
            PlayerAppearanceService.HostBroadcastAllSavedAppearances(_profileStore);
        }

        public static void HostSaveSlotProfile(int slotIndex, UnitDataModel unit, bool allowOverwriteWithBasicBook = false)
        {
            if (CoopSessionState.Role != CoopRole.Host || _profileStore == null || unit == null) return;
            PlayerLoadoutProfileService.HostSaveSlotToProfile(_profileStore, slotIndex, unit, allowOverwriteWithBasicBook);
        }

        public static void HostSaveAndBroadcastAppearance(string playerId, int slotIndex, PlayerAppearanceDto appearance)
        {
            if (CoopSessionState.Role != CoopRole.Host || string.IsNullOrEmpty(playerId) || appearance == null) return;

            var player = FindPlayerById(playerId);
            string playerName = player != null ? player.PlayerName : playerId;

            // Apply updated appearance + projection across all opened floors for both main units and assistants
            var slot = UnitOwnershipService.GetSlotByIndex(slotIndex);
            if (slot != null && !slot.IsExtraAssistant)
            {
                _profileStore?.UpsertAppearance(playerId, playerName, appearance);
            }
            else if (slot != null && _profileStore != null)
            {
                var profile = _profileStore.GetOrCreate(playerId, playerName);
                int asstOrd = PlayerLoadoutProfileService.ComputeAssistantOrdinal(slotIndex);
                var asstDto = _profileStore.GetOrCreateUnitLoadout(profile, true, asstOrd);
                if (asstDto != null)
                {
                    asstDto.HasSavedLoadout = true;
                    asstDto.Appearance = appearance;
                }
                _profileStore.Save();
            }

            var floors = FloorRosterService.GetOpenedFloorsSafe();
            if (floors != null)
            {
                for (int f = 0; f < floors.Count; f++)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                    if (rawUnits != null && slotIndex >= 0 && slotIndex < rawUnits.Count && rawUnits[slotIndex] != null)
                    {
                        PlayerAppearanceService.ApplyToUnit(rawUnits[slotIndex], appearance, applyProjection: true);
                    }
                }
            }

            // Save full slot profile (including Appearance Projection & Workshop Skin) from the active floor
            if (floors != null && floors.Count > 0)
            {
                SephirahType activeSep = global::UI.UIController.Instance != null &&
                                         global::UI.UIController.Instance.CurrentSephirah != SephirahType.None
                    ? global::UI.UIController.Instance.CurrentSephirah
                    : floors[0].Sephirah;
                var activeUnit = UnitOwnershipService.GetUnitBySlot(activeSep, slotIndex);
                if (activeUnit == null)
                {
                    var firstUnits = FloorRosterService.GetRawUnitDataList(floors[0]);
                    if (firstUnits != null && slotIndex >= 0 && slotIndex < firstUnits.Count)
                        activeUnit = firstUnits[slotIndex];
                }
                if (activeUnit != null)
                {
                    HostSaveSlotProfile(slotIndex, activeUnit);
                }
            }

            UnitOwnershipService.ApplyOwnerNameTags();
            SephirahType curSep = global::UI.UIController.Instance != null ? global::UI.UIController.Instance.CurrentSephirah : SephirahType.None;
            var portraitUnit = curSep != SephirahType.None ? UnitOwnershipService.GetUnitBySlot(curSep, slotIndex) : null;
            FloorRosterService.RefreshActiveRosterUi(reloadPortraits: true, singlePortraitUnit: portraitUnit);
            PlayerAppearanceService.HostBroadcastAllSavedAppearances(_profileStore);
            CoopSessionState.StatusMessage = $"{playerName} updated their appearance.";
        }

        public static void HostBroadcastCurrentLobbyState(string notice)
        {
            if (CoopSessionState.Role != CoopRole.Host) return;
            BroadcastLobbyState(notice ?? CoopSessionState.StatusMessage);
        }

        public static void HostOnBattleEndedRestoreReconnects()
        {
            if (CoopSessionState.Role != CoopRole.Host) return;

            bool changed = false;
            var restoredNames = new List<string>();

            for (int i = CoopSessionState.Players.Count - 1; i >= 0; i--)
            {
                var p = CoopSessionState.Players[i];
                if (p.IsHost)
                {
                    p.IsBattleReady = false;
                    continue;
                }

                if (!p.IsConnected)
                {
                    CoopSessionState.Players.RemoveAt(i);
                    changed = true;
                }
                else if (p.IsTakenOverByHost || p.IsWaitingForBattleEnd)
                {
                    p.IsTakenOverByHost = false;
                    p.IsWaitingForBattleEnd = false;
                    p.IsBattleReady = false;
                    restoredNames.Add(p.PlayerName);
                    changed = true;
                }
                else
                {
                    p.IsBattleReady = false;
                }
            }

            if (changed)
            {
                string msg = restoredNames.Count > 0
                    ? $"Battle ended — restored control to: {string.Join(", ", restoredNames)}."
                    : "Battle ended — cleaned up disconnected players.";

                RebuildHostSlotsAndSync(msg);

                var stateNotice = new BattleStateNoticePacket
                {
                    InBattle = false,
                    WaitingForBattleEnd = false,
                    Notice = msg
                };
                _hostServer?.Broadcast(PacketType.BattleStateNotice, JsonUtility.ToJson(stateNotice));
                SharedInventoryService.HostBroadcastSnapshot(msg);
            }
            else
            {
                BroadcastLobbyState(CoopSessionState.StatusMessage);
            }
        }

        private static void BroadcastLobbyState(string notice)
        {
            if (!string.IsNullOrEmpty(notice))
            {
                CoopSessionState.StatusMessage = notice;
            }

            var packet = new LobbyStatePacket
            {
                HostName = CoopSessionState.ConnectedHostName,
                TotalUnits = CoopSessionState.Slots.Count,
                Notice = notice ?? ""
            };

            foreach (var p in CoopSessionState.Players)
            {
                packet.Players.Add(new LobbyPlayerDto
                {
                    PlayerId = p.PlayerId,
                    PlayerName = p.PlayerName,
                    IsHost = p.IsHost,
                    IsConnected = p.IsConnected,
                    IsReady = p.IsReady,
                    IsBattleReady = p.IsBattleReady,
                    IsTakenOverByHost = p.IsTakenOverByHost,
                    IsWaitingForBattleEnd = p.IsWaitingForBattleEnd,
                    IsDummy = p.IsDummy,
                    FloorAffinity = (int)p.FloorAffinity,
                    ExtraAssistants = p.ExtraAssistants
                });
            }

            foreach (var s in CoopSessionState.Slots)
            {
                packet.Slots.Add(new LobbySlotDto
                {
                    SlotIndex = s.SlotIndex,
                    OwnerPlayerId = s.OwnerPlayerId,
                    OwnerPlayerName = s.OwnerPlayerName,
                    FloorAffinity = (int)s.SelectedFloorAffinity,
                    IsExtraAssistant = s.IsExtraAssistant
                });
            }

            _hostServer?.Broadcast(PacketType.LobbyState, PacketSerializer.Serialize(packet));
        }

        private static int CalculateTotalUnits()
        {
            int total = 0;
            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                total += 1 + Math.Max(0, CoopSessionState.Players[i].ExtraAssistants);
            }
            return total;
        }

        private static bool TrimOneExtraAssistant()
        {
            for (int i = CoopSessionState.Players.Count - 1; i >= 0; i--)
            {
                if (CoopSessionState.Players[i].ExtraAssistants > 0)
                {
                    CoopSessionState.Players[i].ExtraAssistants -= 1;
                    SavePlayerProfile(CoopSessionState.Players[i]);
                    return true;
                }
            }
            return false;
        }

        private static void SavePlayerProfile(LobbyPlayerState player)
        {
            if (_profileStore == null || player == null) return;
            _profileStore.Upsert(player.PlayerId, player.PlayerName, player.FloorAffinity, player.ExtraAssistants);
        }

        private static LobbyPlayerState FindPlayerById(string playerId)
        {
            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                if (CoopSessionState.Players[i].PlayerId == playerId)
                {
                    return CoopSessionState.Players[i];
                }
            }
            return null;
        }

        private static string SanitizeIdSegment(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "guest";
            var chars = new char[raw.Length];
            int len = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = char.ToLowerInvariant(raw[i]);
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                {
                    chars[len++] = c;
                }
            }
            return len > 0 ? new string(chars, 0, len) : "guest";
        }

        private static LobbyPlayerState FindPlayerByConnectionId(string connId)
        {
            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                if (CoopSessionState.Players[i].ConnectionId == connId)
                {
                    return CoopSessionState.Players[i];
                }
            }
            return null;
        }
    }
}
