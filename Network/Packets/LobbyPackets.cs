using System;
using System.Collections.Generic;

namespace RuinaSimpleCoop.Network.Packets
{
    public static class ProtocolConstants
    {
        public const string ProtocolVersion = "0.5.0";
    }

    [Serializable]
    public class JoinRequestPacket
    {
        public string PlayerId;
        public string PlayerName;
        public string ProtocolVersion;
        public bool IsDummy;
    }

    [Serializable]
    public class JoinAcceptedPacket
    {
        public string AssignedPlayerId;
        public string HostName;
        public string Message;
    }

    [Serializable]
    public class JoinRejectedPacket
    {
        public string Reason;
    }

    [Serializable]
    public class LobbyPlayerDto
    {
        public string PlayerId;
        public string PlayerName;
        public bool IsHost;
        public bool IsConnected;
        public bool IsReady;
        public bool IsBattleReady;
        public bool IsTakenOverByHost;
        public bool IsWaitingForBattleEnd;
        public bool IsDummy;
        public int FloorAffinity; // SephirahType cast to int
        public int ExtraAssistants;
    }

    [Serializable]
    public class LobbySlotDto
    {
        public int SlotIndex;
        public string OwnerPlayerId;
        public string OwnerPlayerName;
        public int FloorAffinity; // SephirahType cast to int
        public bool IsExtraAssistant;
    }

    [Serializable]
    public class LobbyStatePacket
    {
        public string HostName;
        public int TotalUnits;
        public string Notice;
        public List<LobbyPlayerDto> Players = new List<LobbyPlayerDto>();
        public List<LobbySlotDto> Slots = new List<LobbySlotDto>();
    }

    [Serializable]
    public class FloorAffinityChangePacket
    {
        public string PlayerId;
        public int FloorAffinity; // SephirahType cast to int
    }

    [Serializable]
    public class AddAssistantRequestPacket
    {
        public string TargetPlayerId;
        public int Delta; // +1 or -1
    }

    [Serializable]
    public class ReadyTogglePacket
    {
        public string PlayerId;
        public bool IsReady;
    }

    [Serializable]
    public class DisconnectNoticePacket
    {
        public string Reason;
    }
}
