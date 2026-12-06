using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RuinaSimpleCoop.Network
{
    /// <summary>
    /// Reassembles length-prefixed PacketCodec frames across arbitrary chunk boundaries.
    /// Used by SteamNetworkingSockets (which caps single reliable messages at ~512 KB) so
    /// multi-megabyte HostStateSnapshot packets transfer seamlessly over reliable chunks.
    /// </summary>
    public class FrameReassembler
    {
        private const int HeaderSize = 4;
        private const int TypeSize = 2;

        private readonly string _connectionId;
        private readonly List<byte> _buffer = new List<byte>(4096);

        public FrameReassembler(string connectionId)
        {
            _connectionId = connectionId ?? "peer";
        }

        public void Append(byte[] chunk, int offset, int count, Action<NetPacket> onPacket)
        {
            if (chunk == null || count <= 0) return;

            for (int i = 0; i < count; i++)
            {
                _buffer.Add(chunk[offset + i]);
            }

            while (_buffer.Count >= HeaderSize)
            {
                int bodyLength =
                    _buffer[0] |
                    (_buffer[1] << 8) |
                    (_buffer[2] << 16) |
                    (_buffer[3] << 24);

                if (bodyLength < TypeSize || bodyLength > PacketCodec.MaxBodyLength)
                {
                    _buffer.Clear();
                    throw new InvalidDataException($"Invalid framed packet body length: {bodyLength}");
                }

                int totalFrameSize = HeaderSize + bodyLength;
                if (_buffer.Count < totalFrameSize)
                {
                    break;
                }

                ushort rawType = (ushort)(_buffer[HeaderSize] | (_buffer[HeaderSize + 1] << 8));
                int payloadLen = bodyLength - TypeSize;

                string json = "{}";
                if (payloadLen > 0)
                {
                    byte[] payloadBytes = new byte[payloadLen];
                    _buffer.CopyTo(HeaderSize + TypeSize, payloadBytes, 0, payloadLen);
                    json = Encoding.UTF8.GetString(payloadBytes);
                }

                _buffer.RemoveRange(0, totalFrameSize);

                onPacket?.Invoke(new NetPacket
                {
                    Type = (PacketType)rawType,
                    JsonPayload = json,
                    ConnectionId = _connectionId
                });
            }
        }

        public void Clear()
        {
            _buffer.Clear();
        }
    }
}
