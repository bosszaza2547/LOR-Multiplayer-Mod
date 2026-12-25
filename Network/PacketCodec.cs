using System;
using System.IO;
using System.Net.Sockets;
using System.Text;

namespace RuinaSimpleCoop.Network
{
    public enum PacketType : ushort
    {
        Unknown = 0,
        JoinRequest = 1,
        JoinAccepted = 2,
        JoinRejected = 3,
        LobbyState = 4,
        FloorAffinityChange = 5,
        AddAssistantRequest = 6,
        ReadyToggle = 7,
        Ping = 8,
        Pong = 9,
        DisconnectNotice = 10,

        // Phase 3: Shared Inventory (FCFS), Loadout Sync, Story & Stage Entry
        HostStateSnapshot = 20,
        EquipBookRequest = 21,
        AddCardRequest = 22,
        RemoveCardRequest = 23,
        EmptyDeckRequest = 24,
        PassiveSyncRequest = 25,
        LoadoutActionResult = 26,
        StoryOpenSync = 27,
        StoryEndSync = 28,
        StagePrepareSync = 29,
        StageStartBattleSync = 30,
        StageFloorSync = 31,
        StageLeavePrepareSync = 32,
        StageToggleSync = 33,
        LoadoutDeltaSync = 34,
        RequestFullSnapshot = 35,

        // Phase 4: Battle Sync & Combat UX
        BattleRngSeedSync = 40,
        BattleSpeedSync = 41,
        BattleCardActionRequest = 42,
        BattleCardActionSync = 43,
        BattleTurnStartSync = 44,
        BattleReadyToggle = 45,
        BattleStateNotice = 46,
        BattleRollDiceSync = 47,
        BattleRoundStateSync = 48,
        AppearanceSyncRequest = 49,
        AppearanceSyncBroadcast = 50,
        BattleSymbolSyncRequest = 51,
        BattleSceneReady = 52,
        BattleActionQueueSync = 53,
        BattleDiceRollStreamSync = 54,
        BattlePostActionSync = 55,

        // Phase 5: Per-Player Abnormality & E.G.O Selection
        EmotionOfferBatch = 60,
        EmotionChoiceSubmit = 61,
        EmotionStatusUpdate = 62,
        EmotionApplyBatch = 63
    }

    public class NetPacket
    {
        public PacketType Type;
        public string JsonPayload;
        public string ConnectionId;
    }

    /// <summary>
    /// Length-prefixed TCP framing:
    /// [4-byte int32 LE bodyLength] [2-byte ushort LE packetType] [UTF-8 JSON payload]
    /// </summary>
    public static class PacketCodec
    {
        public const int MaxBodyLength = 16 * 1024 * 1024; // 16 MB guard for compressed save snapshots
        private const int HeaderSize = 4;
        private const int TypeSize = 2;

        public static byte[] Encode(PacketType type, string jsonPayload)
        {
            byte[] payloadBytes = string.IsNullOrEmpty(jsonPayload)
                ? Array.Empty<byte>()
                : Encoding.UTF8.GetBytes(jsonPayload);

            int bodyLength = TypeSize + payloadBytes.Length;
            if (bodyLength > MaxBodyLength)
            {
                throw new InvalidOperationException($"Packet body exceeds max size ({bodyLength} > {MaxBodyLength}).");
            }

            byte[] frame = new byte[HeaderSize + bodyLength];

            // 4-byte little-endian body length
            frame[0] = (byte)(bodyLength & 0xFF);
            frame[1] = (byte)((bodyLength >> 8) & 0xFF);
            frame[2] = (byte)((bodyLength >> 16) & 0xFF);
            frame[3] = (byte)((bodyLength >> 24) & 0xFF);

            // 2-byte little-endian packet type
            ushort rawType = (ushort)type;
            frame[4] = (byte)(rawType & 0xFF);
            frame[5] = (byte)((rawType >> 8) & 0xFF);

            if (payloadBytes.Length > 0)
            {
                Buffer.BlockCopy(payloadBytes, 0, frame, HeaderSize + TypeSize, payloadBytes.Length);
            }

            return frame;
        }

        public static NetPacket ReadFrameBlocking(NetworkStream stream, string connectionId)
        {
            byte[] lengthBuf = new byte[HeaderSize];
            if (!ReadExact(stream, lengthBuf, 0, HeaderSize))
            {
                return null; // Clean EOF
            }

            int bodyLength =
                lengthBuf[0] |
                (lengthBuf[1] << 8) |
                (lengthBuf[2] << 16) |
                (lengthBuf[3] << 24);

            if (bodyLength < TypeSize || bodyLength > MaxBodyLength)
            {
                throw new InvalidDataException($"Invalid packet body length: {bodyLength}");
            }

            byte[] bodyBuf = new byte[bodyLength];
            if (!ReadExact(stream, bodyBuf, 0, bodyLength))
            {
                return null;
            }

            ushort rawType = (ushort)(bodyBuf[0] | (bodyBuf[1] << 8));
            int payloadLen = bodyLength - TypeSize;
            string json = payloadLen > 0
                ? Encoding.UTF8.GetString(bodyBuf, TypeSize, payloadLen)
                : "{}";

            return new NetPacket
            {
                Type = (PacketType)rawType,
                JsonPayload = json,
                ConnectionId = connectionId
            };
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int totalRead = 0;
            while (totalRead < count)
            {
                int read = stream.Read(buffer, offset + totalRead, count - totalRead);
                if (read <= 0)
                {
                    return false;
                }
                totalRead += read;
            }
            return true;
        }
    }
}
