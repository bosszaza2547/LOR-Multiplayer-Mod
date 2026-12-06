using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;

namespace RuinaSimpleCoop.Network
{
    public enum ServerEventType
    {
        ClientConnected,
        PacketReceived,
        ClientDisconnected
    }

    public class ServerEvent
    {
        public ServerEventType Type;
        public string ConnectionId;
        public string RemoteEndPoint;
        public NetPacket Packet;
        public string Reason;
    }

    public class TcpHostServer : ICoopHostTransport
    {
        private class ClientPeer
        {
            public string ConnectionId;
            public string RemoteEndPoint;
            public TcpClient Client;
            public NetworkStream Stream;
            public readonly object SendLock = new object();
            public volatile bool Closed;
        }

        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;
        private int _nextConnNum;

        private readonly ConcurrentDictionary<string, ClientPeer> _peers =
            new ConcurrentDictionary<string, ClientPeer>();
        private readonly ConcurrentQueue<ServerEvent> _events =
            new ConcurrentQueue<ServerEvent>();

        public CoopTransportMode Mode => CoopTransportMode.Tcp;
        public bool IsRunning => _running;
        public int Port { get; private set; }
        public int ConnectedPeerCount => _peers.Count;
        public string TransportSummary => $"TCP port {Port}";

        public void Tick()
        {
            // TCP uses background accept/receive threads; events are dequeued directly.
        }

        public bool Start(int port, out string error)
        {
            error = null;
            if (_running)
            {
                Stop();
            }

            try
            {
                Port = port;
                _listener = new TcpListener(IPAddress.Any, port);
                _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _listener.Start();
                _running = true;

                _acceptThread = new Thread(AcceptLoop)
                {
                    IsBackground = true,
                    Name = "RuinaCoop_TcpAccept"
                };
                _acceptThread.Start();

                Debug.Log($"[RuinaSimpleCoop] TCP Host started on port {port}.");
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Debug.LogError($"[RuinaSimpleCoop] Failed to start TCP Host on port {port}: {ex}");
                Stop();
                return false;
            }
        }

        public void Stop()
        {
            _running = false;

            try
            {
                _listener?.Stop();
            }
            catch
            {
                // Ignore listener stop errors during shutdown
            }
            _listener = null;

            foreach (var kv in _peers)
            {
                ClosePeer(kv.Value, notifyEvent: false, reason: "Host closed");
            }
            _peers.Clear();

            while (_events.TryDequeue(out _)) { }
        }

        public bool TryDequeueEvent(out ServerEvent evt)
        {
            return _events.TryDequeue(out evt);
        }

        public void SendTo(string connectionId, PacketType type, string jsonPayload)
        {
            if (!_running || string.IsNullOrEmpty(connectionId)) return;
            if (!_peers.TryGetValue(connectionId, out var peer) || peer.Closed) return;

            byte[] frame = PacketCodec.Encode(type, jsonPayload);
            SendFrame(peer, frame);
        }

        public void Broadcast(PacketType type, string jsonPayload, string excludeConnectionId = null)
        {
            if (!_running) return;
            byte[] frame = PacketCodec.Encode(type, jsonPayload);

            foreach (var kv in _peers)
            {
                if (!string.IsNullOrEmpty(excludeConnectionId) && kv.Key == excludeConnectionId)
                {
                    continue;
                }
                SendFrame(kv.Value, frame);
            }
        }

        public void DisconnectClient(string connectionId, string reason = "Disconnected by Host")
        {
            if (string.IsNullOrEmpty(connectionId)) return;
            if (_peers.TryRemove(connectionId, out var peer))
            {
                ClosePeer(peer, notifyEvent: true, reason: reason);
            }
        }

        private void SendFrame(ClientPeer peer, byte[] frame)
        {
            if (peer == null || peer.Closed) return;

            try
            {
                lock (peer.SendLock)
                {
                    if (peer.Closed) return;
                    peer.Stream.Write(frame, 0, frame.Length);
                    peer.Stream.Flush();
                }
            }
            catch (Exception ex)
            {
                if (_peers.TryRemove(peer.ConnectionId, out _))
                {
                    ClosePeer(peer, notifyEvent: true, reason: $"Send failed: {ex.Message}");
                }
            }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    client.NoDelay = true;
                    try { client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true); } catch { }

                    int idNum = Interlocked.Increment(ref _nextConnNum);
                    string connId = $"conn_{idNum}";
                    string ep = client.Client?.RemoteEndPoint?.ToString() ?? "unknown";

                    var peer = new ClientPeer
                    {
                        ConnectionId = connId,
                        RemoteEndPoint = ep,
                        Client = client,
                        Stream = client.GetStream()
                    };

                    _peers[connId] = peer;

                    _events.Enqueue(new ServerEvent
                    {
                        Type = ServerEventType.ClientConnected,
                        ConnectionId = connId,
                        RemoteEndPoint = ep
                    });

                    var recvThread = new Thread(() => ReceiveLoop(peer))
                    {
                        IsBackground = true,
                        Name = $"RuinaCoop_Recv_{connId}"
                    };
                    recvThread.Start();
                }
                catch (SocketException)
                {
                    if (!_running) break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (_running)
                    {
                        Debug.LogWarning($"[RuinaSimpleCoop] AcceptLoop error: {ex.Message}");
                    }
                }
            }
        }

        private void ReceiveLoop(ClientPeer peer)
        {
            string disconnectReason = "Disconnected";
            try
            {
                while (_running && !peer.Closed)
                {
                    NetPacket packet = PacketCodec.ReadFrameBlocking(peer.Stream, peer.ConnectionId);
                    if (packet == null)
                    {
                        disconnectReason = "Remote closed connection";
                        break;
                    }

                    _events.Enqueue(new ServerEvent
                    {
                        Type = ServerEventType.PacketReceived,
                        ConnectionId = peer.ConnectionId,
                        RemoteEndPoint = peer.RemoteEndPoint,
                        Packet = packet
                    });
                }
            }
            catch (Exception ex)
            {
                if (_running && !peer.Closed)
                {
                    disconnectReason = ex.Message;
                }
            }
            finally
            {
                if (_peers.TryRemove(peer.ConnectionId, out _))
                {
                    ClosePeer(peer, notifyEvent: _running, reason: disconnectReason);
                }
            }
        }

        private void ClosePeer(ClientPeer peer, bool notifyEvent, string reason)
        {
            if (peer == null || peer.Closed) return;
            peer.Closed = true;

            try { peer.Stream?.Close(); } catch { }
            try { peer.Client?.Close(); } catch { }

            if (notifyEvent)
            {
                _events.Enqueue(new ServerEvent
                {
                    Type = ServerEventType.ClientDisconnected,
                    ConnectionId = peer.ConnectionId,
                    RemoteEndPoint = peer.RemoteEndPoint,
                    Reason = reason
                });
            }
        }
    }
}
