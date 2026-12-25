using System;
using System.Collections.Generic;
using HarmonyLib;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Lobby;
using RuinaSimpleCoop.Network;
using RuinaSimpleCoop.Network.Packets;
using UnityEngine;

namespace RuinaSimpleCoop.Features.BattleSync
{
    /// <summary>
    /// Layer 2 of Full Combat Lockstep Sync:
    /// Host-authoritative Combat Dice result stream.
    /// Host broadcasts the exact rolled & final dice values for every BattleDiceBehavior.RollDice call.
    /// Client overwrites _diceResultValue / _diceFinalResultValue when Host's roll is buffered,
    /// and cleanly falls back to BattleDiceDeterminismService if a packet has not arrived yet.
    /// </summary>
    public static class BattleCombatDiceStreamService
    {
        private static readonly AccessTools.FieldRef<BattleDiceBehavior, int> DiceResultValueRef =
            AccessTools.FieldRefAccess<BattleDiceBehavior, int>("_diceResultValue");
        private static readonly AccessTools.FieldRef<BattleDiceBehavior, int> DiceFinalResultValueRef =
            AccessTools.FieldRefAccess<BattleDiceBehavior, int>("_diceFinalResultValue");

        private static readonly Dictionary<ulong, int> RollAttempts = new Dictionary<ulong, int>();
        private static readonly Dictionary<ulong, BattleDiceRollStreamSyncPacket> HostRollBuffer =
            new Dictionary<ulong, BattleDiceRollStreamSyncPacket>();

        private static int _diceSeqInAction;
        private static int _clientHostHits;
        private static int _clientFallbackHits;
        private static int _clientValueOverrides;

        public static void Reset(int preserveAfterSessionId = int.MaxValue)
        {
            RollAttempts.Clear();
            _diceSeqInAction = 0;
            _clientHostHits = 0;
            _clientFallbackHits = 0;
            _clientValueOverrides = 0;

            if (preserveAfterSessionId == int.MaxValue)
            {
                HostRollBuffer.Clear();
            }
            else
            {
                var toRemove = new List<ulong>();
                foreach (var kv in HostRollBuffer)
                {
                    if (kv.Value == null || kv.Value.BattleSessionId <= preserveAfterSessionId)
                    {
                        toRemove.Add(kv.Key);
                    }
                }
                for (int i = 0; i < toRemove.Count; i++)
                {
                    HostRollBuffer.Remove(toRemove[i]);
                }
            }
        }

        public static void OnRoundStarted(int roundTurn)
        {
            if (CoopSessionState.Role == CoopRole.Client && (_clientFallbackHits > 0 || _clientValueOverrides > 0))
            {
                Debug.Log($"[RuinaSimpleCoop] DiceStream Round summary — HostHits={_clientHostHits}, FallbackHits={_clientFallbackHits}, Overrides={_clientValueOverrides}");
            }

            RollAttempts.Clear();
            _diceSeqInAction = 0;
            _clientHostHits = 0;
            _clientFallbackHits = 0;
            _clientValueOverrides = 0;

            var staleKeys = new List<ulong>();
            foreach (var kv in HostRollBuffer)
            {
                if (kv.Value == null || kv.Value.RoundTurn < roundTurn)
                {
                    staleKeys.Add(kv.Key);
                }
            }
            for (int i = 0; i < staleKeys.Count; i++)
            {
                HostRollBuffer.Remove(staleKeys[i]);
            }
        }

        public static void OnActionStarted(int roundTurn, int actionSeq)
        {
            _diceSeqInAction = 0;
        }

        public static void HostRecordAndBroadcastRoll(BattleDiceBehavior dice)
        {
            if (CoopSessionState.Role != CoopRole.Host || !BattleTurnSyncService.IsBattleActive) return;
            if (dice == null || DiceResultValueRef == null) return;

            try
            {
                int round = StageController.Instance != null ? StageController.Instance.RoundTurn : BattleActionQueueSyncService.CurrentRoundTurn;
                int actionSeq = BattleActionQueueSyncService.CurrentActionSeq;
                int diceSeq = ++_diceSeqInAction;

                int faction = dice.owner != null ? (int)dice.owner.faction : 0;
                int unitIndex = dice.owner != null ? dice.owner.index : 0;
                int slotOrder = dice.card != null ? dice.card.slotOrder : 0;
                int diceIndex = dice.Index;

                int attempt = NextAttempt(round, actionSeq, faction, unitIndex, slotOrder, diceIndex);
                int rolledValue = DiceResultValueRef(dice);
                int finalValue = DiceFinalResultValueRef != null ? DiceFinalResultValueRef(dice) : dice.DiceResultValue;

                var pkt = new BattleDiceRollStreamSyncPacket
                {
                    BattleSessionId = StageSync.StageSyncService.CurrentBattleSessionId,
                    RoundTurn = round,
                    ActionSeq = actionSeq,
                    DiceSeq = diceSeq,
                    Faction = faction,
                    UnitIndex = unitIndex,
                    SlotOrder = slotOrder,
                    DiceIndex = diceIndex,
                    Attempt = attempt,
                    RolledValue = rolledValue,
                    FinalValue = finalValue
                };

                CoopLobbyManager.HostBroadcast(PacketType.BattleDiceRollStreamSync, JsonUtility.ToJson(pkt));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] HostRecordAndBroadcastRoll warning: {ex.Message}");
            }
        }

        public static void ClientReceiveDiceRoll(BattleDiceRollStreamSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;

            int activeSessionId = StageSync.StageSyncService.CurrentBattleSessionId;
            if (activeSessionId > 0 && pkt.BattleSessionId > 0 && pkt.BattleSessionId < activeSessionId)
            {
                return;
            }

            ulong key = MakeRollKey(
                pkt.RoundTurn,
                pkt.ActionSeq,
                pkt.Faction,
                pkt.UnitIndex,
                pkt.SlotOrder,
                pkt.DiceIndex,
                pkt.Attempt);

            HostRollBuffer[key] = pkt;
        }

        /// <summary>
        /// Attempts to apply Host's authoritative dice result for this RollDice call.
        /// Returns true if Host's result was found and applied; false if Client should fall back to deterministic hash.
        /// </summary>
        public static bool ClientTryApplyHostRoll(BattleDiceBehavior dice)
        {
            if (CoopSessionState.Role != CoopRole.Client || !BattleTurnSyncService.IsBattleActive) return false;
            if (dice == null || DiceResultValueRef == null) return false;

            try
            {
                int round = StageController.Instance != null ? StageController.Instance.RoundTurn : BattleActionQueueSyncService.CurrentRoundTurn;
                int actionSeq = BattleActionQueueSyncService.CurrentActionSeq;
                _diceSeqInAction++;

                int faction = dice.owner != null ? (int)dice.owner.faction : 0;
                int unitIndex = dice.owner != null ? dice.owner.index : 0;
                int slotOrder = dice.card != null ? dice.card.slotOrder : 0;
                int diceIndex = dice.Index;

                int attempt = NextAttempt(round, actionSeq, faction, unitIndex, slotOrder, diceIndex);
                ulong key = MakeRollKey(round, actionSeq, faction, unitIndex, slotOrder, diceIndex, attempt);

                if (HostRollBuffer.TryGetValue(key, out var hostPkt) && hostPkt != null)
                {
                    HostRollBuffer.Remove(key);
                    _clientHostHits++;

                    int prevRolled = DiceResultValueRef(dice);
                    if (prevRolled != hostPkt.RolledValue)
                    {
                        _clientValueOverrides++;
                    }

                    DiceResultValueRef(dice) = hostPkt.RolledValue;
                    dice.UpdateDiceFinalValue();

                    if (DiceFinalResultValueRef != null && hostPkt.FinalValue > 0 && DiceFinalResultValueRef(dice) != hostPkt.FinalValue)
                    {
                        DiceFinalResultValueRef(dice) = hostPkt.FinalValue;
                    }

                    return true;
                }

                _clientFallbackHits++;
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ClientTryApplyHostRoll warning: {ex.Message}");
                return false;
            }
        }

        private static int NextAttempt(int round, int actionSeq, int faction, int unitIndex, int slotOrder, int diceIndex)
        {
            ulong attemptKey = MakeAttemptKey(round, actionSeq, faction, unitIndex, slotOrder, diceIndex);
            RollAttempts.TryGetValue(attemptKey, out int attempt);
            RollAttempts[attemptKey] = attempt + 1;
            return attempt;
        }

        private static ulong MakeAttemptKey(int round, int actionSeq, int faction, int unitIndex, int slotOrder, int diceIndex)
        {
            ulong h = 14695981039346656037UL;
            h = (h ^ (ulong)(uint)round) * 1099511628211UL;
            h = (h ^ (ulong)(uint)actionSeq) * 1099511628211UL;
            h = (h ^ (ulong)(uint)faction) * 1099511628211UL;
            h = (h ^ (ulong)(uint)unitIndex) * 1099511628211UL;
            h = (h ^ (ulong)(uint)slotOrder) * 1099511628211UL;
            h = (h ^ (ulong)(uint)diceIndex) * 1099511628211UL;
            return h;
        }

        private static ulong MakeRollKey(int round, int actionSeq, int faction, int unitIndex, int slotOrder, int diceIndex, int attempt)
        {
            ulong h = MakeAttemptKey(round, actionSeq, faction, unitIndex, slotOrder, diceIndex);
            h = (h ^ (ulong)(uint)attempt) * 1099511628211UL;
            h ^= h >> 30;
            h *= 0xBF58476D1CE4E5B9UL;
            h ^= h >> 27;
            h *= 0x94D049BB133111EBUL;
            h ^= h >> 31;
            return h;
        }
    }
}
