using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Network.Packets;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace RuinaSimpleCoop.Network.Steam
{
    public class SteamHostTransport : ICoopHostTransport
    {
        private class SteamPeer
        {
            public string ConnectionId;
            public ulong SteamId;
            public Connection Connection;
            public FrameReassembler Reassembler;
            public volatile bool Closed;
        }

        private class CoopSocketManager : SocketManager
        {
            public SteamHostTransport Owner;

            public override void OnConnecting(Connection connection, ConnectionInfo info)
            {
                if (Owner == null || !Owner._running)
                {
                    connection.Close(false, 0, "Host closed");
                    return;
                }

                connection.Accept();
            }

            public override void OnConnected(Connection connection, ConnectionInfo info)
            {
                base.OnConnected(connection, info);
                Owner?.HandlePeerConnected(connection, info);
            }

            public override void OnDisconnected(Connection connection, ConnectionInfo info)
            {
                base.OnDisconnected(connection, info);
                Owner?.HandlePeerDisconnected(connection, info);
            }

            public override void OnMessage(
                Connection connection,
                NetIdentity identity,
                IntPtr data,
                int size,
                long messageNum,
                long recvTime,
                int channel)
            {
                Owner?.HandlePeerMessage(connection, data, size);
            }
        }

        private CoopSocketManager _socketManager;
        private Task<Lobby?> _createLobbyTask;
        private Lobby? _activeLobby;
        private string _hostName = "Host";
        private volatile bool _running;

        private readonly Dictionary<uint, SteamPeer> _peersByHandle = new Dictionary<uint, SteamPeer>();
        private readonly Dictionary<string, SteamPeer> _peersById = new Dictionary<string, SteamPeer>();
        private readonly ConcurrentQueue<ServerEvent> _events = new ConcurrentQueue<ServerEvent>();

        public CoopTransportMode Mode => CoopTransportMode.SteamP2P;
        public bool IsRunning => _running;
        public int ConnectedPeerCount => _peersById.Count;
        public ulong LobbyId => _activeLobby.HasValue ? _activeLobby.Value.Id.Value : 0UL;
        public bool IsCreatingLobby => _createLobbyTask != null && !_createLobbyTask.IsCompleted;

        public string TransportSummary => LobbyId != 0UL
            ? $"Steam Lobby {LobbyId}"
            : "Steam P2P (creating lobby...)";

        public Action<ulong> OnLobbyCreated;
        public Action<string> OnLobbyCreateFailed;

        public bool Start(string hostName, out string error)
        {
            error = null;
            if (_running)
            {
                Stop();
            }

            if (!SteamLobbyHelper.IsSteamReady)
            {
                error = "Steam is not running or not logged in. Launch Library of Ruina via Steam.";
                return false;
            }

            try
            {
                _hostName = string.IsNullOrWhiteSpace(hostName) ? "Host" : hostName.Trim();
                SteamLobbyHelper.EnsureHooksRegistered();
                SteamLobbyHelper.EnsureRelayInitialized();

                _socketManager = SteamNetworkingSockets.CreateRelaySocket<CoopSocketManager>(SteamLobbyHelper.VirtualPort);
                if (_socketManager == null)
                {
                    error = "Failed to create Steam Relay socket.";
                    return false;
                }
                _socketManager.Owner = this;
                _running = true;

                _createLobbyTask = SteamMatchmaking.CreateLobbyAsync(CoopSessionState.MaxUnitsPerFloor);
                Debug.Log($"[RuinaSimpleCoop] Steam Host relay socket started. Creating Steam Lobby...");
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Debug.LogError($"[RuinaSimpleCoop] Failed to start Steam Host: {ex}");
                Stop();
                return false;
            }
        }

        public void Tick()
        {
            if (!_running) return;

            PollCreateLobbyTask();

            try
            {
                _socketManager?.Receive(64);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] SteamHost Receive error: {ex.Message}");
            }
        }

        public void Stop()
        {
            _running = false;
            _createLobbyTask = null;

            foreach (var kv in _peersByHandle)
            {
                kv.Value.Closed = true;
                try { kv.Value.Connection.Close(false, 0, "Host closed"); } catch { }
            }
            _peersByHandle.Clear();
            _peersById.Clear();

            if (_socketManager != null)
            {
                _socketManager.Owner = null;
                try { _socketManager.Close(); } catch { }
                _socketManager = null;
            }

            if (_activeLobby.HasValue)
            {
                try { _activeLobby.Value.Leave(); } catch { }
                _activeLobby = null;
            }

            while (_events.TryDequeue(out _)) { }
        }

        public bool TryDequeueEvent(out ServerEvent evt)
        {
            return _events.TryDequeue(out evt);
        }

        public void SendTo(string connectionId, PacketType type, string jsonPayload)
        {
            if (!_running || string.IsNullOrEmpty(connectionId)) return;
            if (!_peersById.TryGetValue(connectionId, out var peer) || peer.Closed) return;

            byte[] frame = PacketCodec.Encode(type, jsonPayload);
            SendFrame(peer, frame);
        }

        public void Broadcast(PacketType type, string jsonPayload, string excludeConnectionId = null)
        {
            if (!_running || _peersById.Count == 0) return;

            byte[] frame = PacketCodec.Encode(type, jsonPayload);
            var snapshot = new List<SteamPeer>(_peersById.Values);
            for (int i = 0; i < snapshot.Count; i++)
            {
                var peer = snapshot[i];
                if (!string.IsNullOrEmpty(excludeConnectionId) && peer.ConnectionId == excludeConnectionId)
                {
                    continue;
                }
                SendFrame(peer, frame);
            }
        }

        public void DisconnectClient(string connectionId, string reason = "Disconnected by Host")
        {
            if (string.IsNullOrEmpty(connectionId)) return;
            if (!_peersById.TryGetValue(connectionId, out var peer)) return;

            RemovePeerAndNotify(peer, reason, closeConnection: true);
        }

        private void PollCreateLobbyTask()
        {
            if (_createLobbyTask == null || !_createLobbyTask.IsCompleted) return;

            var task = _createLobbyTask;
            _createLobbyTask = null;

            try
            {
                if (task.IsFaulted)
                {
                    string msg = task.Exception?.GetBaseException()?.Message ?? "Unknown Steam Lobby error";
                    Debug.LogError($"[RuinaSimpleCoop] Steam CreateLobbyAsync faulted: {msg}");
                    OnLobbyCreateFailed?.Invoke(msg);
                    return;
                }

                Lobby? created = task.Result;
                if (!created.HasValue)
                {
                    Debug.LogError("[RuinaSimpleCoop] Steam CreateLobbyAsync returned null.");
                    OnLobbyCreateFailed?.Invoke("Steam could not create a lobby.");
                    return;
                }

                Lobby lobby = created.Value;
                lobby.SetPublic();
                lobby.SetJoinable(true);
                lobby.SetData(SteamLobbyHelper.LobbyDataModKey, SteamLobbyHelper.LobbyDataModValue);
                lobby.SetData(SteamLobbyHelper.LobbyDataHostSteamIdKey, SteamLobbyHelper.LocalSteamId.ToString());
                lobby.SetData(SteamLobbyHelper.LobbyDataHostNameKey, _hostName);
                lobby.SetData(SteamLobbyHelper.LobbyDataProtocolKey, ProtocolConstants.ProtocolVersion);

                _activeLobby = lobby;
                Debug.Log($"[RuinaSimpleCoop] Steam Lobby created: {lobby.Id.Value}");
                OnLobbyCreated?.Invoke(lobby.Id.Value);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[RuinaSimpleCoop] Steam Lobby setup error: {ex}");
                OnLobbyCreateFailed?.Invoke(ex.Message);
            }
        }

        private void SendFrame(SteamPeer peer, byte[] frame)
        {
            if (peer == null || peer.Closed) return;

            try
            {
                Steamworks.Result res = SteamLobbyHelper.SendChunkedReliable(peer.Connection, frame);
                if (res != Steamworks.Result.OK)
                {
                    Debug.LogWarning($"[RuinaSimpleCoop] Steam SendMessage to {peer.ConnectionId} returned {res}.");
                    if (res == Steamworks.Result.NoConnection || res == Steamworks.Result.InvalidState)
                    {
                        RemovePeerAndNotify(peer, $"Steam send failed ({res})", closeConnection: true);
                    }
                }
            }
            catch (Exception ex)
            {
                RemovePeerAndNotify(peer, $"Steam send exception: {ex.Message}", closeConnection: true);
            }
        }

        private void HandlePeerConnected(Connection connection, ConnectionInfo info)
        {
            if (!_running) return;

            ulong steamId = info.Identity.SteamId.Value;
            string connId = steamId != 0UL ? $"steam_{steamId}_{connection.Id}" : $"steam_conn_{connection.Id}";

            var peer = new SteamPeer
            {
                ConnectionId = connId,
                SteamId = steamId,
                Connection = connection,
                Reassembler = new FrameReassembler(connId)
            };

            _peersByHandle[connection.Id] = peer;
            _peersById[connId] = peer;

            _events.Enqueue(new ServerEvent
            {
                Type = ServerEventType.ClientConnected,
                ConnectionId = connId,
                RemoteEndPoint = $"Steam:{steamId}"
            });
        }

        private void HandlePeerDisconnected(Connection connection, ConnectionInfo info)
        {
            if (!_peersByHandle.TryGetValue(connection.Id, out var peer)) return;
            string reason = info.EndReason != 0 ? info.EndReason.ToString() : "Remote disconnected";
            RemovePeerAndNotify(peer, reason, closeConnection: true);
        }

        private void HandlePeerMessage(Connection connection, IntPtr data, int size)
        {
            if (!_running || size <= 0) return;
            if (!_peersByHandle.TryGetValue(connection.Id, out var peer) || peer.Closed) return;

            try
            {
                byte[] buf = new byte[size];
                Marshal.Copy(data, buf, 0, size);

                peer.Reassembler.Append(buf, 0, size, packet =>
                {
                    _events.Enqueue(new ServerEvent
                    {
                        Type = ServerEventType.PacketReceived,
                        ConnectionId = peer.ConnectionId,
                        RemoteEndPoint = $"Steam:{peer.SteamId}",
                        Packet = packet
                    });
                });
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] SteamHost packet decode error from {peer.ConnectionId}: {ex.Message}");
                RemovePeerAndNotify(peer, $"Corrupt packet: {ex.Message}", closeConnection: true);
            }
        }

        private void RemovePeerAndNotify(SteamPeer peer, string reason, bool closeConnection)
        {
            if (peer == null || peer.Closed) return;
            peer.Closed = true;

            _peersByHandle.Remove(peer.Connection.Id);
            _peersById.Remove(peer.ConnectionId);

            if (closeConnection)
            {
                try { peer.Connection.Close(false, 0, reason ?? "Disconnected"); } catch { }
            }

            if (_running)
            {
                _events.Enqueue(new ServerEvent
                {
                    Type = ServerEventType.ClientDisconnected,
                    ConnectionId = peer.ConnectionId,
                    RemoteEndPoint = $"Steam:{peer.SteamId}",
                    Reason = reason
                });
            }
        }
    }
}
