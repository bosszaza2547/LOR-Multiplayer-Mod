namespace RuinaSimpleCoop.Network
{
    public enum CoopTransportMode
    {
        Tcp,
        SteamP2P
    }

    public interface ICoopHostTransport
    {
        CoopTransportMode Mode { get; }
        bool IsRunning { get; }
        int ConnectedPeerCount { get; }
        string TransportSummary { get; }

        void Tick();
        void Stop();
        bool TryDequeueEvent(out ServerEvent evt);
        void SendTo(string connectionId, PacketType type, string jsonPayload);
        void Broadcast(PacketType type, string jsonPayload, string excludeConnectionId = null);
        void DisconnectClient(string connectionId, string reason = "Disconnected by Host");
    }

    public interface ICoopClientTransport
    {
        CoopTransportMode Mode { get; }
        bool IsConnected { get; }
        bool IsConnecting { get; }
        string TransportSummary { get; }

        void Tick();
        void Disconnect();
        bool TryDequeueEvent(out ClientEvent evt);
        bool Send(PacketType type, string jsonPayload);
    }
}
