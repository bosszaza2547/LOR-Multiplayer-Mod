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
    /// Layer 1 of Full Combat Lockstep Sync:
    /// Host-authoritative action queue ordering (_allCardList) right after ArrangeCardsPhase,
    /// plus deterministic per-round ActionSeq tracking shared by Layer 2 (dice stream) and Layer 3 (post-action sync).
    /// </summary>
    public static class BattleActionQueueSyncService
    {
        public const float QueueWaitTimeoutSeconds = 3.0f;

        private static readonly AccessTools.FieldRef<StageController, List<BattlePlayingCardDataInUnitModel>> AllCardListRef =
            AccessTools.FieldRefAccess<StageController, List<BattlePlayingCardDataInUnitModel>>("_allCardList");

        private static readonly Dictionary<int, BattleActionQueueSyncPacket> PendingQueues =
            new Dictionary<int, BattleActionQueueSyncPacket>();

        private static int _lastHostBroadcastRound = -1;
        private static int _appliedQueueRound = -1;
        private static int _waitingQueueRound = -1;
        private static float _waitingQueueStartedAt;

        public static int CurrentRoundTurn { get; private set; }
        public static int CurrentActionSeq { get; private set; }

        public static void Reset(int preserveAfterSessionId = int.MaxValue)
        {
            if (preserveAfterSessionId == int.MaxValue)
            {
                PendingQueues.Clear();
            }
            else
            {
                var toRemove = new List<int>();
                foreach (var kv in PendingQueues)
                {
                    if (kv.Value == null || kv.Value.BattleSessionId <= preserveAfterSessionId)
                    {
                        toRemove.Add(kv.Key);
                    }
                }
                for (int i = 0; i < toRemove.Count; i++)
                {
                    PendingQueues.Remove(toRemove[i]);
                }
            }

            _lastHostBroadcastRound = -1;
            _appliedQueueRound = -1;
            _waitingQueueRound = -1;
            _waitingQueueStartedAt = 0f;
            CurrentRoundTurn = 0;
            CurrentActionSeq = 0;
        }

        public static void OnRoundStarted(int roundTurn)
        {
            CurrentRoundTurn = roundTurn;
            CurrentActionSeq = 0;
            _appliedQueueRound = -1;
            _waitingQueueRound = -1;
            _waitingQueueStartedAt = 0f;

            var staleRounds = new List<int>();
            foreach (var kv in PendingQueues)
            {
                if (kv.Key < roundTurn) staleRounds.Add(kv.Key);
            }
            for (int i = 0; i < staleRounds.Count; i++)
            {
                PendingQueues.Remove(staleRounds[i]);
            }
        }

        public static void HostCaptureAndBroadcastQueue(StageController stage)
        {
            if (CoopSessionState.Role != CoopRole.Host || stage == null || AllCardListRef == null) return;

            int round = stage.RoundTurn;
            if (_lastHostBroadcastRound == round) return;
            _lastHostBroadcastRound = round;

            CurrentRoundTurn = round;
            CurrentActionSeq = 0;

            var allCards = AllCardListRef(stage);
            var pkt = new BattleActionQueueSyncPacket
            {
                BattleSessionId = StageSync.StageSyncService.CurrentBattleSessionId,
                RoundTurn = round
            };

            if (allCards != null)
            {
                for (int i = 0; i < allCards.Count; i++)
                {
                    var card = allCards[i];
                    if (card == null || card.owner == null) continue;

                    var cid = card.card != null ? card.card.GetID() : null;
                    bool isClash = IsClashCard(card);

                    pkt.Entries.Add(new ActionQueueEntryDto
                    {
                        Faction = (int)card.owner.faction,
                        UnitIndex = card.owner.index,
                        SlotOrder = card.slotOrder,
                        CardId = cid != null ? cid.id : -1,
                        CardPackageId = cid != null ? (cid.packageId ?? "") : "",
                        TargetFaction = card.target != null ? (int)card.target.faction : -1,
                        TargetUnitIndex = card.target != null ? card.target.index : -1,
                        TargetSlotOrder = card.targetSlotOrder,
                        IsClash = isClash
                    });
                }
            }

            CoopLobbyManager.HostBroadcast(PacketType.BattleActionQueueSync, PacketSerializer.Serialize(pkt));
        }

        public static void ClientReceiveActionQueue(BattleActionQueueSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;

            int activeSessionId = StageSync.StageSyncService.CurrentBattleSessionId;
            if (activeSessionId > 0 && pkt.BattleSessionId > 0 && pkt.BattleSessionId < activeSessionId)
            {
                return;
            }

            PendingQueues[pkt.RoundTurn] = pkt;

            // If Client already finished ArrangeCardsPhase for this round and is waiting, apply immediately
            var stage = StageController.Instance;
            if (stage != null && stage.RoundTurn == pkt.RoundTurn && _appliedQueueRound != pkt.RoundTurn)
            {
                if (stage.Phase == StageController.StagePhase.ActivateStartBattleEffect ||
                    stage.Phase == StageController.StagePhase.WaitStartBattleEffect ||
                    stage.Phase == StageController.StagePhase.ChangeMapPhase ||
                    stage.Phase == StageController.StagePhase.SetCurrentDiceAction)
                {
                    TryApplyQueueToStage(stage);
                }
            }
        }

        internal static void ClientOnArrangeCardsFinished(StageController stage)
        {
            if (CoopSessionState.Role != CoopRole.Client || stage == null) return;

            int round = stage.RoundTurn;
            CurrentRoundTurn = round;
            CurrentActionSeq = 0;
            _appliedQueueRound = -1;
            _waitingQueueRound = -1;
            _waitingQueueStartedAt = 0f;

            TryApplyQueueToStage(stage);
        }

        /// <summary>
        /// Returns true if StageController.SetCurrentDiceActionPhase should proceed,
        /// or false to hold for a frame while waiting for Host's queue or previous post-action sync.
        /// Always falls back after timeout so Client can never softlock.
        /// </summary>
        internal static bool ClientCanProceedSetCurrentDiceAction(StageController stage)
        {
            if (CoopSessionState.Role != CoopRole.Client || stage == null) return true;

            int round = stage.RoundTurn;

            // Gate 1: Wait for Host's BattleActionQueueSync for this round (max 3s fallback)
            if (_appliedQueueRound != round)
            {
                if (TryApplyQueueToStage(stage))
                {
                    _waitingQueueRound = -1;
                }
                else
                {
                    if (_waitingQueueRound != round)
                    {
                        _waitingQueueRound = round;
                        _waitingQueueStartedAt = Time.realtimeSinceStartup;
                    }

                    if (Time.realtimeSinceStartup - _waitingQueueStartedAt < QueueWaitTimeoutSeconds)
                    {
                        return false;
                    }

                    Debug.LogWarning($"[RuinaSimpleCoop] ActionQueueSync timeout on Round {round} — falling back to local queue order.");
                    _appliedQueueRound = round;
                    _waitingQueueRound = -1;
                }
            }

            // Gate 2: Wait briefly for Layer 3 Post-Action snapshot of the previous action (max 0.25s fallback)
            if (CurrentActionSeq > 0 && BattlePostActionSyncService.ClientShouldWaitBeforeNextAction(round, CurrentActionSeq))
            {
                return false;
            }

            return true;
        }

        internal static void OnActionDispatched(int roundTurn)
        {
            CurrentRoundTurn = roundTurn;
            CurrentActionSeq++;
            BattleCombatDiceStreamService.OnActionStarted(roundTurn, CurrentActionSeq);
        }

        private static bool TryApplyQueueToStage(StageController stage)
        {
            if (stage == null || AllCardListRef == null) return false;

            int round = stage.RoundTurn;
            if (!PendingQueues.TryGetValue(round, out var pkt) || pkt == null)
            {
                return false;
            }

            int activeSessionId = StageSync.StageSyncService.CurrentBattleSessionId;
            if (activeSessionId > 0 && pkt.BattleSessionId > 0 && pkt.BattleSessionId != activeSessionId)
            {
                PendingQueues.Remove(round);
                return false;
            }

            PendingQueues.Remove(round);
            _appliedQueueRound = round;

            try
            {
                var allCards = AllCardListRef(stage);
                if (allCards == null || allCards.Count == 0 || pkt.Entries == null || pkt.Entries.Count == 0)
                {
                    return true;
                }

                var remaining = new List<BattlePlayingCardDataInUnitModel>(allCards);
                var reordered = new List<BattlePlayingCardDataInUnitModel>(allCards.Count);
                var bom = BattleObjectManager.instance;

                for (int i = 0; i < pkt.Entries.Count; i++)
                {
                    var entry = pkt.Entries[i];
                    if (entry == null) continue;

                    int matchIdx = FindMatchingCardIndex(remaining, entry);
                    if (matchIdx < 0) continue;

                    var matched = remaining[matchIdx];
                    remaining.RemoveAt(matchIdx);

                    // Align target & targetSlotOrder to Host's authoritative entry so clash pairing matches 100%
                    if (bom != null && entry.TargetFaction >= 0 && entry.TargetUnitIndex >= 0)
                    {
                        var desiredTarget = bom.GetUnitWithIndex((Faction)entry.TargetFaction, entry.TargetUnitIndex);
                        if (desiredTarget != null && !desiredTarget.IsDead())
                        {
                            matched.target = desiredTarget;
                            matched.targetSlotOrder = entry.TargetSlotOrder;
                        }
                    }

                    reordered.Add(matched);
                }

                // Append any unmatched local cards so nothing is dropped
                for (int i = 0; i < remaining.Count; i++)
                {
                    reordered.Add(remaining[i]);
                }

                allCards.Clear();
                allCards.AddRange(reordered);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] TryApplyQueueToStage warning: {ex.Message}");
            }

            return true;
        }

        private static int FindMatchingCardIndex(List<BattlePlayingCardDataInUnitModel> pool, ActionQueueEntryDto entry)
        {
            int fallbackIdx = -1;
            for (int i = 0; i < pool.Count; i++)
            {
                var c = pool[i];
                if (c == null || c.owner == null) continue;
                if ((int)c.owner.faction != entry.Faction || c.owner.index != entry.UnitIndex || c.slotOrder != entry.SlotOrder)
                {
                    continue;
                }

                var cid = c.card != null ? c.card.GetID() : null;
                if (cid != null && cid.id == entry.CardId &&
                    string.Equals(cid.packageId ?? "", entry.CardPackageId ?? "", StringComparison.Ordinal))
                {
                    return i;
                }

                if (fallbackIdx < 0)
                {
                    fallbackIdx = i;
                }
            }
            return fallbackIdx;
        }

        private static bool IsClashCard(BattlePlayingCardDataInUnitModel card)
        {
            if (card == null || card.owner == null || card.target == null) return false;
            var targetAry = card.target.cardSlotDetail?.cardAry;
            if (targetAry == null || card.targetSlotOrder < 0 || card.targetSlotOrder >= targetAry.Count) return false;

            var targetCard = targetAry[card.targetSlotOrder];
            return targetCard != null && targetCard.target == card.owner && targetCard.targetSlotOrder == card.slotOrder;
        }
    }

    [HarmonyPatch(typeof(StageController))]
    public static class BattleActionQueuePatches
    {
        [HarmonyPatch("ArrangeCardsPhase")]
        [HarmonyPostfix]
        public static void ArrangeCardsPhase_Postfix(StageController __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline || __instance == null) return;

            if (CoopSessionState.Role == CoopRole.Host)
            {
                BattleActionQueueSyncService.HostCaptureAndBroadcastQueue(__instance);
            }
            else if (CoopSessionState.Role == CoopRole.Client)
            {
                BattleActionQueueSyncService.ClientOnArrangeCardsFinished(__instance);
            }
        }

        [HarmonyPatch("SetCurrentDiceActionPhase")]
        [HarmonyPrefix]
        public static bool SetCurrentDiceActionPhase_Prefix(StageController __instance, out StageController.StagePhase __state)
        {
            __state = __instance != null ? __instance.Phase : StageController.StagePhase.RoundStartPhase_UI;
            if (CoopSessionState.Role == CoopRole.Offline || __instance == null) return true;

            if (CoopSessionState.Role == CoopRole.Client)
            {
                return BattleActionQueueSyncService.ClientCanProceedSetCurrentDiceAction(__instance);
            }

            return true;
        }

        [HarmonyPatch("SetCurrentDiceActionPhase")]
        [HarmonyPostfix]
        public static void SetCurrentDiceActionPhase_Postfix(StageController __instance, StageController.StagePhase __state)
        {
            if (CoopSessionState.Role == CoopRole.Offline || __instance == null) return;
            if (__state != StageController.StagePhase.SetCurrentDiceAction) return;

            var nextPhase = __instance.Phase;
            if (nextPhase != StageController.StagePhase.SetCurrentDiceAction &&
                nextPhase != StageController.StagePhase.RoundEndPhase &&
                nextPhase != StageController.StagePhase.RoundEndPhase_two &&
                nextPhase != StageController.StagePhase.EndBattle &&
                nextPhase != StageController.StagePhase.EndBattle2)
            {
                BattleActionQueueSyncService.OnActionDispatched(__instance.RoundTurn);
            }
        }
    }
}
