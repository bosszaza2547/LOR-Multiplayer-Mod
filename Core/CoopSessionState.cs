using System;
using System.Collections.Generic;
using RuinaSimpleCoop.Config;
using RuinaSimpleCoop.Network.Packets;

namespace RuinaSimpleCoop.Core
{
    public enum CoopRole
    {
        Offline,
        Host,
        Client
    }

    public class LobbyPlayerState
    {
        public string PlayerId;
        public string PlayerName;
        public string ConnectionId; // Host-only transport key (null for local host)
        public bool IsHost;
        public bool IsConnected;
        public bool IsReady;
        public bool IsBattleReady;
        public bool IsTakenOverByHost;
        public bool IsWaitingForBattleEnd;
        public bool IsDummy;
        public SephirahType FloorAffinity = SephirahType.None;
        public int ExtraAssistants;
    }

    public class CoopUnitSlot
    {
        public int SlotIndex;
        public string OwnerPlayerId;
        public string OwnerPlayerName;
        public SephirahType SelectedFloorAffinity = SephirahType.None;
        public bool IsExtraAssistant;
    }

    public static class CoopSessionState
    {
        public const int MaxUnitsPerFloor = 5;

        public static readonly SephirahType[] SelectableFloors =
        {
            SephirahType.None,
            SephirahType.Malkuth,
            SephirahType.Yesod,
            SephirahType.Hod,
            SephirahType.Netzach,
            SephirahType.Tiphereth,
            SephirahType.Gebura,
            SephirahType.Chesed,
            SephirahType.Binah,
            SephirahType.Hokma,
            SephirahType.Keter
        };

        public static ModConfig Config { get; private set; }
        public static CoopRole Role { get; set; } = CoopRole.Offline;
        public static bool IsMenuOpen { get; set; } = false;
        public static string StatusMessage { get; set; } = "Offline Mode";
        public static string ConnectedHostName { get; set; } = "";
        public static string AssignedPlayerId { get; set; } = "";
        public static int ActivePort { get; set; } = 7777;
        public static bool IsClientSaveIsolated { get; set; } = false;
        public static bool IsSpectatorMode { get; set; } = false;
        public static bool IsWaitingForBattleEnd { get; set; } = false;
        private static int _networkSyncDepth;

        /// <summary>
        /// Re-entrant depth counter so nested network sync calls (e.g. TickClient ->
        /// ApplyBattleSettingEnabledSlots -> OnClickBattleStart) never prematurely clear
        /// the outer sync guard and block themselves.
        /// </summary>
        public static bool IsApplyingNetworkSync
        {
            get => _networkSyncDepth > 0;
            set
            {
                if (value) _networkSyncDepth++;
                else if (_networkSyncDepth > 0) _networkSyncDepth--;
            }
        }

        public static void ResetNetworkSyncGuard()
        {
            _networkSyncDepth = 0;
        }
        public static long SnapshotVersion { get; set; } = 0;

        public static List<LobbyPlayerState> Players { get; } = new List<LobbyPlayerState>();
        public static List<CoopUnitSlot> Slots { get; } = new List<CoopUnitSlot>();

        public static string LocalPlayerId =>
            !string.IsNullOrEmpty(AssignedPlayerId)
                ? AssignedPlayerId
                : (Config != null ? Config.PlayerId : "local");

        public static void Initialize(ModConfig config)
        {
            Config = config ?? new ModConfig();
            ActivePort = Config.DefaultPort;
            RebuildOfflineSlots();
        }

        public static int GetDesiredUnitCount()
        {
            if (Role != CoopRole.Offline && Slots.Count > 0)
            {
                return Math.Max(1, Math.Min(MaxUnitsPerFloor, Slots.Count));
            }

            if (Config == null) return 1;
            int count = Config.TargetUnitCount;
            if (count < 1) return 1;
            if (count > MaxUnitsPerFloor) return MaxUnitsPerFloor;
            return count;
        }

        public static void SetTargetUnitCount(int count)
        {
            if (Config == null) return;
            if (count < 1) count = 1;
            if (count > MaxUnitsPerFloor) count = MaxUnitsPerFloor;
            Config.TargetUnitCount = count;
            Config.Save();
            if (Role == CoopRole.Offline)
            {
                RebuildOfflineSlots();
            }
        }

        public static LobbyPlayerState GetLocalPlayer()
        {
            string localId = LocalPlayerId;
            for (int i = 0; i < Players.Count; i++)
            {
                if (Players[i].PlayerId == localId)
                {
                    return Players[i];
                }
            }
            return null;
        }

        public static bool IsValidFloorAffinity(SephirahType floor)
        {
            for (int i = 0; i < SelectableFloors.Length; i++)
            {
                if (SelectableFloors[i] == floor) return true;
            }
            return false;
        }

        public static string FormatFloorAffinity(SephirahType floor)
        {
            return floor == SephirahType.None ? "Auto (Stage)" : floor.ToString();
        }

        public static void RebuildOfflineSlots()
        {
            Players.Clear();
            Slots.Clear();
            ConnectedHostName = "";

            int count = Config != null ? Math.Max(1, Math.Min(MaxUnitsPerFloor, Config.TargetUnitCount)) : 1;
            string hostName = Config != null ? Config.PlayerName : "Host";

            for (int i = 0; i < count; i++)
            {
                Slots.Add(new CoopUnitSlot
                {
                    SlotIndex = i,
                    OwnerPlayerId = i == 0 ? LocalPlayerId : $"slot_{i}",
                    OwnerPlayerName = i == 0 ? $"{hostName} (Patron)" : $"Co-op Assistant #{i}",
                    IsExtraAssistant = i > 0
                });
            }
        }

        public static void ApplyLobbyState(LobbyStatePacket packet)
        {
            if (packet == null) return;

            ConnectedHostName = packet.HostName ?? "";
            Players.Clear();
            if (packet.Players != null)
            {
                foreach (var dto in packet.Players)
                {
                    Players.Add(new LobbyPlayerState
                    {
                        PlayerId = dto.PlayerId,
                        PlayerName = dto.PlayerName,
                        IsHost = dto.IsHost,
                        IsConnected = dto.IsConnected,
                        IsReady = dto.IsReady,
                        IsBattleReady = dto.IsBattleReady,
                        IsTakenOverByHost = dto.IsTakenOverByHost,
                        IsWaitingForBattleEnd = dto.IsWaitingForBattleEnd,
                        IsDummy = dto.IsDummy,
                        FloorAffinity = (SephirahType)dto.FloorAffinity,
                        ExtraAssistants = dto.ExtraAssistants
                    });
                }
            }

            Slots.Clear();
            if (packet.Slots != null)
            {
                foreach (var dto in packet.Slots)
                {
                    Slots.Add(new CoopUnitSlot
                    {
                        SlotIndex = dto.SlotIndex,
                        OwnerPlayerId = dto.OwnerPlayerId,
                        OwnerPlayerName = dto.OwnerPlayerName,
                        SelectedFloorAffinity = (SephirahType)dto.FloorAffinity,
                        IsExtraAssistant = dto.IsExtraAssistant
                    });
                }
            }

            if (!string.IsNullOrEmpty(packet.Notice))
            {
                StatusMessage = packet.Notice;
            }
        }
    }
}
