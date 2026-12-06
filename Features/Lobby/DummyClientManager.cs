using System;
using System.Collections.Generic;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Network;
using RuinaSimpleCoop.Network.Packets;
using UnityEngine;

namespace RuinaSimpleCoop.Features.Lobby
{
    public class DummyClientInstance
    {
        public string DummyId;
        public string DummyName;
        public TcpClientConnection Connection;
        public bool IsAccepted;
        public bool IsReady;
        public SephirahType FloorAffinity = SephirahType.None;
        public string Status = "Connecting...";
    }

    /// <summary>
    /// Spawns real local TCP dummy clients over 127.0.0.1 to test Lobby,
    /// Floor Affinity, Ready state, 5-unit cap, and ProfileStore solo.
    /// </summary>
    public static class DummyClientManager
    {
        private static readonly List<DummyClientInstance> Dummies = new List<DummyClientInstance>();
        private static int _nextDummyNumber = 1;

        public static IReadOnlyList<DummyClientInstance> ActiveDummies => Dummies;

        public static void SpawnDummy(int port)
        {
            if (CoopSessionState.Role != CoopRole.Host)
            {
                CoopSessionState.StatusMessage = "Start Hosting first before spawning a Dummy Client.";
                return;
            }

            if (Dummies.Count >= CoopSessionState.MaxUnitsPerFloor - 1)
            {
                CoopSessionState.StatusMessage = $"Max {CoopSessionState.MaxUnitsPerFloor - 1} dummy clients reached.";
                return;
            }

            int num = _nextDummyNumber++;
            string dummyId = $"dummy_{num}";
            string dummyName = $"Dummy #{num}";

            var conn = new TcpClientConnection();
            var dummy = new DummyClientInstance
            {
                DummyId = dummyId,
                DummyName = dummyName,
                Connection = conn,
                Status = $"Connecting to 127.0.0.1:{port}..."
            };

            Dummies.Add(dummy);
            conn.Connect("127.0.0.1", port);
        }

        public static void ToggleDummyReady(string dummyId)
        {
            var dummy = Find(dummyId);
            if (dummy == null || !dummy.IsAccepted || !dummy.Connection.IsConnected) return;

            dummy.IsReady = !dummy.IsReady;
            var pkt = new ReadyTogglePacket
            {
                PlayerId = dummy.DummyId,
                IsReady = dummy.IsReady
            };
            dummy.Connection.Send(PacketType.ReadyToggle, JsonUtility.ToJson(pkt));
        }

        public static void CycleDummyFloorAffinity(string dummyId)
        {
            var dummy = Find(dummyId);
            if (dummy == null || !dummy.IsAccepted || !dummy.Connection.IsConnected) return;

            var floors = CoopSessionState.SelectableFloors;
            int idx = Array.IndexOf(floors, dummy.FloorAffinity);
            int nextIdx = (idx + 1) % floors.Length;
            dummy.FloorAffinity = floors[nextIdx];

            var pkt = new FloorAffinityChangePacket
            {
                PlayerId = dummy.DummyId,
                FloorAffinity = (int)dummy.FloorAffinity
            };
            dummy.Connection.Send(PacketType.FloorAffinityChange, JsonUtility.ToJson(pkt));
        }

        public static void DisconnectDummy(string dummyId)
        {
            var dummy = Find(dummyId);
            if (dummy == null) return;

            dummy.Connection?.Disconnect();
            Dummies.Remove(dummy);
        }

        public static void DisconnectAll()
        {
            for (int i = 0; i < Dummies.Count; i++)
            {
                Dummies[i].Connection?.Disconnect();
            }
            Dummies.Clear();
            _nextDummyNumber = 1;
        }

        public static void Tick()
        {
            for (int i = Dummies.Count - 1; i >= 0; i--)
            {
                var dummy = Dummies[i];
                if (dummy.Connection == null)
                {
                    Dummies.RemoveAt(i);
                    continue;
                }

                bool remove = false;
                while (dummy.Connection.TryDequeueEvent(out var evt))
                {
                    switch (evt.Type)
                    {
                        case ClientEventType.Connected:
                        {
                            dummy.Status = "Sending JoinRequest...";
                            var req = new JoinRequestPacket
                            {
                                PlayerId = dummy.DummyId,
                                PlayerName = dummy.DummyName,
                                ProtocolVersion = ProtocolConstants.ProtocolVersion,
                                IsDummy = true
                            };
                            dummy.Connection.Send(PacketType.JoinRequest, JsonUtility.ToJson(req));
                            break;
                        }

                        case ClientEventType.ConnectFailed:
                        case ClientEventType.Disconnected:
                            dummy.Status = evt.Message;
                            remove = true;
                            break;

                        case ClientEventType.PacketReceived:
                            HandleDummyPacket(dummy, evt.Packet, ref remove);
                            break;
                    }
                }

                if (remove)
                {
                    dummy.Connection.Disconnect();
                    Dummies.RemoveAt(i);
                }
            }
        }

        private static void HandleDummyPacket(DummyClientInstance dummy, NetPacket packet, ref bool remove)
        {
            if (packet == null) return;

            switch (packet.Type)
            {
                case PacketType.JoinAccepted:
                    dummy.IsAccepted = true;
                    dummy.Status = "In Lobby";
                    break;

                case PacketType.JoinRejected:
                {
                    var rej = JsonUtility.FromJson<JoinRejectedPacket>(packet.JsonPayload);
                    CoopSessionState.StatusMessage = $"{dummy.DummyName} rejected: {rej?.Reason}";
                    remove = true;
                    break;
                }

                case PacketType.LobbyState:
                {
                    var state = JsonUtility.FromJson<LobbyStatePacket>(packet.JsonPayload);
                    if (state?.Players != null)
                    {
                        foreach (var p in state.Players)
                        {
                            if (p.PlayerId == dummy.DummyId)
                            {
                                dummy.IsReady = p.IsReady;
                                dummy.FloorAffinity = (SephirahType)p.FloorAffinity;
                                break;
                            }
                        }
                    }
                    break;
                }

                case PacketType.DisconnectNotice:
                    remove = true;
                    break;
            }
        }

        private static DummyClientInstance Find(string dummyId)
        {
            for (int i = 0; i < Dummies.Count; i++)
            {
                if (Dummies[i].DummyId == dummyId) return Dummies[i];
            }
            return null;
        }
    }
}
