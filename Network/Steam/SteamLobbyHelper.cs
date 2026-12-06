using System;
using System.Collections.Concurrent;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace RuinaSimpleCoop.Network.Steam
{
    /// <summary>
    /// Safe wrapper around Facepunch.Steamworks lifecycle, Steam Lobby invite hooks,
    /// relay initialization, and chunked reliable message sending.
    /// </summary>
    public static class SteamLobbyHelper
    {
        public const int VirtualPort = 0;
        public const int MaxChunkBytes = 256 * 1024; // 256 KB (safely under SteamNetworkingSockets 512 KB cap)
        public const string LobbyDataModKey = "mod";
        public const string LobbyDataModValue = "RuinaSimpleCoop";
        public const string LobbyDataHostSteamIdKey = "host_steam_id";
        public const string LobbyDataHostNameKey = "host_name";
        public const string LobbyDataProtocolKey = "protocol";

        private static bool _hooksRegistered;
        private static bool _relayInitialized;
        private static bool _checkedStartupArgs;
        private static readonly ConcurrentQueue<ulong> _pendingJoinLobbyIds = new ConcurrentQueue<ulong>();

        public static bool IsSteamReady
        {
            get
            {
                try
                {
                    return SteamClient.IsValid && SteamClient.IsLoggedOn;
                }
                catch
                {
                    return false;
                }
            }
        }

        public static string LocalSteamName
        {
            get
            {
                try
                {
                    return SteamClient.IsValid ? SteamClient.Name : "";
                }
                catch
                {
                    return "";
                }
            }
        }

        public static ulong LocalSteamId
        {
            get
            {
                try
                {
                    return SteamClient.IsValid ? SteamClient.SteamId.Value : 0UL;
                }
                catch
                {
                    return 0UL;
                }
            }
        }

        /// <summary>
        /// Lazily registers SteamFriends invite callbacks once Library of Ruina has initialized SteamClient.
        /// </summary>
        public static void EnsureHooksRegistered()
        {
            if (_hooksRegistered || !IsSteamReady) return;

            try
            {
                SteamFriends.OnGameLobbyJoinRequested += OnGameLobbyJoinRequested;
                _hooksRegistered = true;
                Debug.Log($"[RuinaSimpleCoop] Steam hooks registered (User: {SteamClient.Name}, SteamID: {SteamClient.SteamId.Value}).");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Failed to register Steam hooks: {ex.Message}");
            }

            if (!_checkedStartupArgs)
            {
                _checkedStartupArgs = true;
                CheckStartupConnectLobbyArg();
            }
        }

        public static void EnsureRelayInitialized()
        {
            if (_relayInitialized || !IsSteamReady) return;

            try
            {
                SteamNetworkingUtils.InitRelayNetworkAccess();
                // Allow large HostStateSnapshot bursts (up to 8 MB queued in send buffer)
                try
                {
                    SteamNetworkingUtils.SendBufferSize = 8 * 1024 * 1024;
                }
                catch
                {
                    // Non-fatal if Steamworks rejects custom buffer size
                }
                _relayInitialized = true;
                Debug.Log("[RuinaSimpleCoop] Steam SDR Relay network access initialized.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] InitRelayNetworkAccess warning: {ex.Message}");
            }
        }

        public static bool TryDequeuePendingJoinLobby(out ulong lobbyId)
        {
            return _pendingJoinLobbyIds.TryDequeue(out lobbyId);
        }

        public static bool TryOpenInviteOverlay(ulong lobbyId)
        {
            if (!IsSteamReady || lobbyId == 0UL) return false;
            try
            {
                SteamFriends.OpenGameInviteOverlay(lobbyId);
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Failed to open Steam invite overlay: {ex.Message}");
                return false;
            }
        }

        public static Steamworks.Result SendChunkedReliable(Connection connection, byte[] frame)
        {
            if (frame == null || frame.Length == 0) return Steamworks.Result.OK;

            if (frame.Length <= MaxChunkBytes)
            {
                return connection.SendMessage(frame, SendType.Reliable);
            }

            int offset = 0;
            while (offset < frame.Length)
            {
                int chunkLen = Math.Min(MaxChunkBytes, frame.Length - offset);
                Steamworks.Result res = connection.SendMessage(frame, offset, chunkLen, SendType.Reliable);
                if (res != Steamworks.Result.OK)
                {
                    return res;
                }
                offset += chunkLen;
            }

            return Steamworks.Result.OK;
        }

        private static void OnGameLobbyJoinRequested(Lobby lobby, SteamId friendId)
        {
            ulong lobbyId = lobby.Id.Value;
            if (lobbyId != 0UL)
            {
                Debug.Log($"[RuinaSimpleCoop] Steam invite/join requested for lobby {lobbyId} from friend {friendId.Value}.");
                _pendingJoinLobbyIds.Enqueue(lobbyId);
            }
        }

        private static void CheckStartupConnectLobbyArg()
        {
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                if (args == null) return;
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (string.Equals(args[i], "+connect_lobby", StringComparison.OrdinalIgnoreCase) &&
                        ulong.TryParse(args[i + 1], out ulong lobbyId) &&
                        lobbyId != 0UL)
                    {
                        Debug.Log($"[RuinaSimpleCoop] Detected startup +connect_lobby {lobbyId}.");
                        _pendingJoinLobbyIds.Enqueue(lobbyId);
                        break;
                    }
                }
            }
            catch
            {
                // Ignore command-line parsing issues
            }
        }
    }
}
