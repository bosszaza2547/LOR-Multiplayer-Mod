using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace RuinaSimpleCoop.Network.Steam
{
    public class SteamClientTransport : ICoopClientTransport
    {
        private const float ConnectTimeoutSeconds = 15f;

        private class CoopConnectionManager : ConnectionManager
        {
            public SteamClientTransport Owner;

            public override void OnConnected(ConnectionInfo info)
            {
                base.OnConnected(info);
                Owner?.HandleConnected();
            }

            public override void OnDisconnected(ConnectionInfo info)
            {
                base.OnDisconnected(info);
                string reason = info.EndReason != 0 ? info.EndReason.ToString() : "Disconnected from Steam Host";
                Owner?.HandleDisconnected(reason);
            }

            public override void OnMessage(IntPtr data, int size, long messageNum, long recvTime, int channel)
            {
                Owner?.HandleMessage(data, size);
            }
        }

        private CoopConnectionManager _connManager;
        private Task<Lobby?> _joinLobbyTask;
        private Lobby? _joinedLobby;
        private FrameReassembler _reassembler;

        private readonly ConcurrentQueue<ClientEvent> _events = new ConcurrentQueue<ClientEvent>();
        private volatile bool _running;
        private volatile bool _connected;
        private float _connectStartedAt;

        public CoopTransportMode Mode => CoopTransportMode.SteamP2P;
        public bool IsConnected => _connected;
        public bool IsConnecting => _running && !_connected;
        public ulong TargetLobbyId { get; private set; }
        public ulong TargetHostSteamId { get; private set; }

        public string TransportSummary => TargetLobbyId != 0UL
            ? $"Steam Lobby {TargetLobbyId}"
            : $"Steam Host {TargetHostSteamId}";

        public void ConnectToLobby(ulong lobbyId)
        {
            Disconnect();

            if (!SteamLobbyHelper.IsSteamReady)
            {
                _events.Enqueue(new ClientEvent
                {
                    Type = ClientEventType.ConnectFailed,
                    Message = "Steam is not running or not logged in."
                });
                return;
            }

            if (lobbyId == 0UL)
            {
                _events.Enqueue(new ClientEvent
                {
                    Type = ClientEventType.ConnectFailed,
                    Message = "Invalid Steam Lobby ID."
                });
                return;
            }

            try
            {
                SteamLobbyHelper.EnsureHooksRegistered();
                SteamLobbyHelper.EnsureRelayInitialized();

                TargetLobbyId = lobbyId;
                TargetHostSteamId = 0UL;
                _running = true;
                _connected = false;
                _connectStartedAt = Time.realtimeSinceStartup;
                _reassembler = new FrameReassembler("steam_host");

                _joinLobbyTask = SteamMatchmaking.JoinLobbyAsync(lobbyId);
                Debug.Log($"[RuinaSimpleCoop] Joining Steam Lobby {lobbyId}...");
            }
            catch (Exception ex)
            {
                FailConnect($"Steam JoinLobby failed: {ex.Message}");
            }
        }

        public void Tick()
        {
            if (!_running) return;

            PollJoinLobbyTask();

            if (_connManager != null)
            {
                try
                {
                    _connManager.Receive(64);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[RuinaSimpleCoop] SteamClient Receive error: {ex.Message}");
                }
            }

            if (!_connected && _running && (Time.realtimeSinceStartup - _connectStartedAt) > ConnectTimeoutSeconds)
            {
                FailConnect("Steam Relay connection timed out.");
            }
        }

        public void Disconnect()
        {
            _running = false;
            _connected = false;
            _joinLobbyTask = null;

            if (_connManager != null)
            {
                _connManager.Owner = null;
                try { _connManager.Close(); } catch { }
                _connManager = null;
            }

            if (_joinedLobby.HasValue)
            {
                try { _joinedLobby.Value.Leave(); } catch { }
                _joinedLobby = null;
            }

            _reassembler?.Clear();
            while (_events.TryDequeue(out _)) { }
        }

        public bool TryDequeueEvent(out ClientEvent evt)
        {
            return _events.TryDequeue(out evt);
        }

        public bool Send(PacketType type, string jsonPayload)
        {
            if (!_connected || _connManager == null) return false;

            try
            {
                byte[] frame = PacketCodec.Encode(type, jsonPayload);
                Steamworks.Result res = SteamLobbyHelper.SendChunkedReliable(_connManager.Connection, frame);
                if (res != Steamworks.Result.OK)
                {
                    Debug.LogWarning($"[RuinaSimpleCoop] SteamClient SendMessage returned {res}.");
                    if (res == Steamworks.Result.NoConnection || res == Steamworks.Result.InvalidState)
                    {
                        HandleDisconnected($"Steam send failed ({res})");
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                HandleDisconnected($"Steam send exception: {ex.Message}");
                return false;
            }
        }

        private void PollJoinLobbyTask()
        {
            if (_joinLobbyTask == null || !_joinLobbyTask.IsCompleted) return;

            var task = _joinLobbyTask;
            _joinLobbyTask = null;

            try
            {
                if (task.IsFaulted)
                {
                    string msg = task.Exception?.GetBaseException()?.Message ?? "JoinLobbyAsync faulted";
                    FailConnect(msg);
                    return;
                }

                Lobby? joined = task.Result;
                if (!joined.HasValue)
                {
                    FailConnect("Could not join Steam Lobby (lobby not found or closed).");
                    return;
                }

                Lobby lobby = joined.Value;
                _joinedLobby = lobby;

                ulong hostSteamId = 0UL;
                string rawHostId = lobby.GetData(SteamLobbyHelper.LobbyDataHostSteamIdKey);
                if (!string.IsNullOrEmpty(rawHostId))
                {
                    ulong.TryParse(rawHostId, out hostSteamId);
                }
                if (hostSteamId == 0UL)
                {
                    hostSteamId = lobby.Owner.Id.Value;
                }

                if (hostSteamId == 0UL)
                {
                    FailConnect("Steam Lobby has no valid Host SteamID.");
                    return;
                }

                if (hostSteamId == SteamLobbyHelper.LocalSteamId)
                {
                    FailConnect("Cannot join your own Steam Lobby on the same Steam account (use TCP 127.0.0.1 for 2-window solo testing).");
                    return;
                }

                TargetHostSteamId = hostSteamId;
                _connManager = SteamNetworkingSockets.ConnectRelay<CoopConnectionManager>(hostSteamId, SteamLobbyHelper.VirtualPort);
                if (_connManager == null)
                {
                    FailConnect("Failed to initiate Steam Relay connection to Host.");
                    return;
                }
                _connManager.Owner = this;
                Debug.Log($"[RuinaSimpleCoop] Joined Steam Lobby {lobby.Id.Value}. Connecting via SDR Relay to Host {hostSteamId}...");
            }
            catch (Exception ex)
            {
                FailConnect($"Steam Lobby join error: {ex.Message}");
            }
        }

        private void HandleConnected()
        {
            if (!_running) return;
            _connected = true;
            _events.Enqueue(new ClientEvent
            {
                Type = ClientEventType.Connected,
                Message = $"Connected via Steam Relay to {TargetHostSteamId}"
            });
        }

        private void HandleDisconnected(string reason)
        {
            bool wasConnected = _connected;
            bool wasRunning = _running;
            _running = false;
            _connected = false;
            _joinLobbyTask = null;

            if (_connManager != null)
            {
                _connManager.Owner = null;
                try { _connManager.Close(); } catch { }
                _connManager = null;
            }

            if (_joinedLobby.HasValue)
            {
                try { _joinedLobby.Value.Leave(); } catch { }
                _joinedLobby = null;
            }

            if (wasConnected)
            {
                _events.Enqueue(new ClientEvent
                {
                    Type = ClientEventType.Disconnected,
                    Message = reason
                });
            }
            else if (wasRunning)
            {
                _events.Enqueue(new ClientEvent
                {
                    Type = ClientEventType.ConnectFailed,
                    Message = reason
                });
            }
        }

        private void HandleMessage(IntPtr data, int size)
        {
            if (!_running || !_connected || size <= 0) return;

            try
            {
                byte[] buf = new byte[size];
                Marshal.Copy(data, buf, 0, size);

                _reassembler.Append(buf, 0, size, packet =>
                {
                    _events.Enqueue(new ClientEvent
                    {
                        Type = ClientEventType.PacketReceived,
                        Packet = packet
                    });
                });
            }
            catch (Exception ex)
            {
                HandleDisconnected($"Steam packet decode error: {ex.Message}");
            }
        }

        private void FailConnect(string message)
        {
            _running = false;
            _connected = false;
            _joinLobbyTask = null;

            if (_connManager != null)
            {
                _connManager.Owner = null;
                try { _connManager.Close(); } catch { }
                _connManager = null;
            }

            if (_joinedLobby.HasValue)
            {
                try { _joinedLobby.Value.Leave(); } catch { }
                _joinedLobby = null;
            }

            _events.Enqueue(new ClientEvent
            {
                Type = ClientEventType.ConnectFailed,
                Message = message
            });
        }
    }
}
