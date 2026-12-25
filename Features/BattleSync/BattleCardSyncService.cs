using System;
using System.Collections.Generic;
using HarmonyLib;
using LOR_BattleUnit_UI;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Lobby;
using RuinaSimpleCoop.Features.Loadout;
using RuinaSimpleCoop.Network;
using RuinaSimpleCoop.Network.Packets;
using UnityEngine;

namespace RuinaSimpleCoop.Features.BattleSync
{
    /// <summary>
    /// Handles battle unit control ownership (including Host Disconnect Takeover),
    /// real-time card/target synchronization across players, target arrow refresh,
    /// and authoritative turn-start card assignment reconciliation.
    /// </summary>
    public static class BattleCardSyncService
    {
        private static readonly Queue<BattleCardActionPacket> PendingClientCardActions = new Queue<BattleCardActionPacket>();
        public static bool IsApplyingRemoteCardAction { get; private set; }

        public static void ClearPendingCardActions()
        {
            PendingClientCardActions.Clear();
        }

        // ------------------------------------------------------------------
        // Ownership & Control Checks
        // ------------------------------------------------------------------

        public static bool CanPlayerControlBattleUnit(string playerId, BattleUnitModel unit, out string ownerName)
        {
            ownerName = "";
            if (CoopSessionState.Role == CoopRole.Offline) return true;
            if (unit == null) return false;
            if (unit.faction != Faction.Player) return false;

            if (CoopSessionState.IsSpectatorMode && !IsPlayerHost(playerId))
            {
                ownerName = CoopSessionState.ConnectedHostName;
                return false;
            }

            if (CoopSessionState.IsWaitingForBattleEnd && !IsPlayerHost(playerId))
            {
                ownerName = CoopSessionState.ConnectedHostName;
                return false;
            }

            int slotIndex = ResolveBattleUnitSlotIndex(unit);
            var slot = UnitOwnershipService.GetSlotByIndex(slotIndex);
            if (slot == null)
            {
                ownerName = CoopSessionState.ConnectedHostName;
                return IsPlayerHost(playerId);
            }

            // Disconnect Takeover: if the owner disconnected mid-battle, Host controls their units
            var ownerPlayer = FindLobbyPlayer(slot.OwnerPlayerId);
            if (ownerPlayer != null && ownerPlayer.IsTakenOverByHost)
            {
                ownerName = $"{CoopSessionState.ConnectedHostName} (Takeover)";
                return IsPlayerHost(playerId);
            }

            ownerName = slot.OwnerPlayerName ?? slot.OwnerPlayerId;
            return string.Equals(slot.OwnerPlayerId, playerId, StringComparison.Ordinal);
        }

        public static bool CanLocalPlayerControlBattleUnit(BattleUnitModel unit, out string ownerName)
        {
            return CanPlayerControlBattleUnit(CoopSessionState.LocalPlayerId, unit, out ownerName);
        }

        public static int ResolveBattleUnitSlotIndex(BattleUnitModel unit)
        {
            if (unit == null) return -1;
            if (unit.UnitData != null && unit.UnitData.unitData != null)
            {
                if (UnitOwnershipService.TryLocateUnit(unit.UnitData.unitData, out _, out int locatedSlot))
                {
                    return locatedSlot;
                }
            }
            return unit.index;
        }

        // ------------------------------------------------------------------
        // Local Outbound Reporting (Host or Client)
        // ------------------------------------------------------------------

        public static void ReportLocalCardEquip(
            BattleUnitModel actor,
            int slotOrder,
            BattleDiceCardModel card,
            BattleUnitModel target,
            int targetSlot)
        {
            if (CoopSessionState.Role == CoopRole.Offline || IsApplyingRemoteCardAction) return;
            if (actor == null || actor.faction != Faction.Player || card == null) return;

            var cardId = card.GetID();
            int handIdx = FindHandIndex(actor, card);
            bool isInstance = card.GetSpec() != null && card.GetSpec().Ranged == LOR_DiceSystem.CardRange.Instance;

            var pkt = new BattleCardActionPacket
            {
                ActionType = BattleCardActionType.Equip,
                UnitIndex = actor.index,
                SlotOrder = slotOrder,
                HandIndex = handIdx,
                CardId = cardId != null ? cardId.id : -1,
                CardPackageId = cardId != null ? (cardId.packageId ?? "") : "",
                TargetFaction = target != null ? (int)target.faction : (int)Faction.Enemy,
                TargetUnitIndex = target != null ? target.index : -1,
                TargetSlotOrder = targetSlot,
                IsInstanceCard = isInstance,
                SenderPlayerId = CoopSessionState.LocalPlayerId
            };

            SendOrBroadcastCardAction(pkt);
        }

        public static void ReportLocalCardUnequip(BattleUnitModel actor, int slotOrder)
        {
            if (CoopSessionState.Role == CoopRole.Offline || IsApplyingRemoteCardAction) return;
            if (actor == null || actor.faction != Faction.Player) return;

            var pkt = new BattleCardActionPacket
            {
                ActionType = BattleCardActionType.Unequip,
                UnitIndex = actor.index,
                SlotOrder = slotOrder,
                HandIndex = -1,
                CardId = -1,
                CardPackageId = "",
                TargetFaction = (int)Faction.Enemy,
                TargetUnitIndex = -1,
                TargetSlotOrder = -1
            };

            SendOrBroadcastCardAction(pkt);
        }

        public static void ReportLocalSwitchTarget(
            BattleUnitModel actor,
            int slotOrder,
            BattleUnitModel newTarget,
            int newTargetSlot)
        {
            if (CoopSessionState.Role == CoopRole.Offline || IsApplyingRemoteCardAction) return;
            if (actor == null || actor.faction != Faction.Player || newTarget == null) return;

            var pkt = new BattleCardActionPacket
            {
                ActionType = BattleCardActionType.SwitchTarget,
                UnitIndex = actor.index,
                SlotOrder = slotOrder,
                HandIndex = -1,
                CardId = -1,
                CardPackageId = "",
                TargetFaction = (int)newTarget.faction,
                TargetUnitIndex = newTarget.index,
                TargetSlotOrder = newTargetSlot
            };

            SendOrBroadcastCardAction(pkt);
        }

        public static void ReportHostUnequipAll()
        {
            if (CoopSessionState.Role != CoopRole.Host || IsApplyingRemoteCardAction) return;

            var pkt = new BattleCardActionPacket
            {
                ActionType = BattleCardActionType.UnequipAll,
                UnitIndex = -1,
                SlotOrder = -1
            };
            CoopLobbyManager.HostBroadcast(PacketType.BattleCardActionSync, JsonUtility.ToJson(pkt));
        }

        private static void SendOrBroadcastCardAction(BattleCardActionPacket pkt)
        {
            string json = JsonUtility.ToJson(pkt);
            if (CoopSessionState.Role == CoopRole.Host)
            {
                CoopLobbyManager.HostBroadcast(PacketType.BattleCardActionSync, json);
                if (pkt.IsInstanceCard)
                {
                    BattleRoundStateSyncService.HostBroadcastMidRoundHandRefresh();
                }
            }
            else if (CoopSessionState.Role == CoopRole.Client)
            {
                CoopLobbyManager.ClientSend(PacketType.BattleCardActionRequest, json);
            }
        }

        // ------------------------------------------------------------------
        // Host & Client Network Handlers
        // ------------------------------------------------------------------

        public static void HostHandleCardActionRequest(string connId, LobbyPlayerState sender, BattleCardActionPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Host || sender == null || pkt == null) return;
            if (!BattleTurnSyncService.IsInCardSelectionPhase) return;

            var actor = BattleObjectManager.instance?.GetUnitWithIndex(Faction.Player, pkt.UnitIndex);
            if (actor == null) return;

            if (!CanPlayerControlBattleUnit(sender.PlayerId, actor, out _))
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Rejected BattleCardAction from {sender.PlayerName} for unit {pkt.UnitIndex}.");
                return;
            }

            if (ApplyCardActionLocally(pkt))
            {
                // Broadcast to all clients so everyone (including other friends) sees the card & target line
                CoopLobbyManager.HostBroadcast(PacketType.BattleCardActionSync, JsonUtility.ToJson(pkt));
                if (pkt.IsInstanceCard)
                {
                    BattleRoundStateSyncService.HostBroadcastMidRoundHandRefresh();
                }
            }
        }

        public static void ClientHandleCardActionSync(BattleCardActionPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;

            // If Client hasn't finished loading into ApplyLibrarianCardPhase (or round state isn't applied yet),
            // queue the card action so cards Host placed early appear as soon as Client catches up.
            if (!BattleTurnSyncService.IsInCardSelectionPhase || BattleRoundStateSyncService.HasPendingRoundState)
            {
                PendingClientCardActions.Enqueue(pkt);
                return;
            }

            ApplyOrSkipClientCardAction(pkt);
        }

        public static void FlushPendingClientCardActions()
        {
            if (CoopSessionState.Role != CoopRole.Client) return;
            if (!BattleTurnSyncService.IsInCardSelectionPhase || BattleRoundStateSyncService.HasPendingRoundState) return;

            while (PendingClientCardActions.Count > 0)
            {
                var pkt = PendingClientCardActions.Dequeue();
                ApplyOrSkipClientCardAction(pkt);
            }
        }

        private static void ApplyOrSkipClientCardAction(BattleCardActionPacket pkt)
        {
            if (pkt == null) return;

            // Avoid re-applying our own action if it's already applied locally
            var actor = BattleObjectManager.instance?.GetUnitWithIndex(Faction.Player, pkt.UnitIndex);
            if (actor != null && CanLocalPlayerControlBattleUnit(actor, out _))
            {
                if (IsActionAlreadyMatchingLocalState(actor, pkt))
                {
                    RefreshBattleTargetingUi(actor);
                    return;
                }
            }

            ApplyCardActionLocally(pkt);
        }

        // ------------------------------------------------------------------
        // Authoritative Turn Snapshot Capture & Apply
        // ------------------------------------------------------------------

        public static List<BattleSlotAssignmentDto> CaptureAllLibrarianAssignments()
        {
            var list = new List<BattleSlotAssignmentDto>();
            var bom = BattleObjectManager.instance;
            if (bom == null) return list;

            var allies = bom.GetAliveList(Faction.Player);
            if (allies == null) return list;

            for (int u = 0; u < allies.Count; u++)
            {
                var unit = allies[u];
                if (unit == null || unit.cardSlotDetail == null || unit.cardSlotDetail.cardAry == null) continue;

                var cardAry = unit.cardSlotDetail.cardAry;
                for (int s = 0; s < cardAry.Count; s++)
                {
                    var playing = cardAry[s];
                    if (playing == null || playing.card == null) continue;

                    var cid = playing.card.GetID();
                    list.Add(new BattleSlotAssignmentDto
                    {
                        UnitIndex = unit.index,
                        SlotOrder = s,
                        HandIndex = -1,
                        CardId = cid != null ? cid.id : -1,
                        CardPackageId = cid != null ? (cid.packageId ?? "") : "",
                        TargetFaction = playing.target != null ? (int)playing.target.faction : (int)Faction.Enemy,
                        TargetUnitIndex = playing.target != null ? playing.target.index : -1,
                        TargetSlotOrder = playing.targetSlotOrder
                    });
                }
            }

            return list;
        }

        public static void ApplyAuthoritativeTurnAssignments(List<BattleSlotAssignmentDto> assignments)
        {
            var bom = BattleObjectManager.instance;
            if (bom == null) return;

            try
            {
                IsApplyingRemoteCardAction = true;

                // Build lookup of desired assignments keyed by (unitIndex, slotOrder)
                var desired = new Dictionary<long, BattleSlotAssignmentDto>();
                if (assignments != null)
                {
                    for (int i = 0; i < assignments.Count; i++)
                    {
                        var a = assignments[i];
                        long key = MakeSlotKey(a.UnitIndex, a.SlotOrder);
                        desired[key] = a;
                    }
                }

                // Step 1: Unequip any slots that differ from Host's authoritative state
                var allies = bom.GetAliveList(Faction.Player);
                if (allies != null)
                {
                    for (int u = 0; u < allies.Count; u++)
                    {
                        var unit = allies[u];
                        if (unit == null || unit.cardSlotDetail == null || unit.cardSlotDetail.cardAry == null) continue;

                        var cardAry = unit.cardSlotDetail.cardAry;
                        for (int s = 0; s < cardAry.Count; s++)
                        {
                            var existing = cardAry[s];
                            if (existing == null) continue;

                            long key = MakeSlotKey(unit.index, s);
                            if (!desired.TryGetValue(key, out var wanted) || !MatchesPlayingCard(existing, wanted))
                            {
                                UnequipSlotInternal(unit, s);
                            }
                        }
                    }
                }

                // Step 2: Equip missing or mismatched slots
                if (assignments != null)
                {
                    for (int i = 0; i < assignments.Count; i++)
                    {
                        var a = assignments[i];
                        var actor = bom.GetUnitWithIndex(Faction.Player, a.UnitIndex);
                        if (actor == null || actor.cardSlotDetail == null || actor.cardSlotDetail.cardAry == null) continue;
                        if (a.SlotOrder < 0 || a.SlotOrder >= actor.cardSlotDetail.cardAry.Count) continue;

                        var existing = actor.cardSlotDetail.cardAry[a.SlotOrder];
                        if (existing != null && MatchesPlayingCard(existing, a)) continue;

                        var card = ResolveCardFromHand(actor, a.HandIndex, a.CardPackageId, a.CardId);
                        var target = bom.GetUnitWithIndex((Faction)a.TargetFaction, a.TargetUnitIndex);
                        if (card != null && target != null)
                        {
                            EquipSlotInternal(actor, a.SlotOrder, card, target, a.TargetSlotOrder);
                        }
                    }
                }

                RefreshBattleTargetingUi();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ApplyAuthoritativeTurnAssignments warning: {ex.Message}");
            }
            finally
            {
                IsApplyingRemoteCardAction = false;
            }
        }

        // ------------------------------------------------------------------
        // Core Local Apply Helpers
        // ------------------------------------------------------------------

        private static bool ApplyCardActionLocally(BattleCardActionPacket pkt)
        {
            var bom = BattleObjectManager.instance;
            if (bom == null || pkt == null) return false;

            try
            {
                IsApplyingRemoteCardAction = true;

                if (pkt.ActionType == BattleCardActionType.UnequipAll)
                {
                    StageController.Instance?.SetUnequipCardAll();
                    RefreshBattleTargetingUi();
                    return true;
                }

                var actor = bom.GetUnitWithIndex(Faction.Player, pkt.UnitIndex);
                if (actor == null || actor.cardSlotDetail == null) return false;

                switch (pkt.ActionType)
                {
                    case BattleCardActionType.Equip:
                    {
                        // Prevent sender from executing an On Play (Instance) card twice when Host echoes it back
                        if (pkt.IsInstanceCard &&
                            !string.IsNullOrEmpty(pkt.SenderPlayerId) &&
                            string.Equals(pkt.SenderPlayerId, CoopSessionState.LocalPlayerId, StringComparison.Ordinal))
                        {
                            return true;
                        }

                        var target = pkt.TargetUnitIndex >= 0
                            ? bom.GetUnitWithIndex((Faction)pkt.TargetFaction, pkt.TargetUnitIndex)
                            : null;

                        if (!pkt.IsInstanceCard && target == null) return false;

                        if (!pkt.IsInstanceCard)
                        {
                            UnequipSlotInternal(actor, pkt.SlotOrder);
                        }

                        var card = ResolveCardFromHand(actor, pkt.HandIndex, pkt.CardPackageId, pkt.CardId);
                        if (card == null) return false;

                        EquipSlotInternal(actor, pkt.SlotOrder, card, target, pkt.TargetSlotOrder);
                        RefreshBattleTargetingUi(actor);
                        return true;
                    }

                    case BattleCardActionType.Unequip:
                    {
                        UnequipSlotInternal(actor, pkt.SlotOrder);
                        RefreshBattleTargetingUi(actor);
                        return true;
                    }

                    case BattleCardActionType.SwitchTarget:
                    {
                        var newTarget = bom.GetUnitWithIndex((Faction)pkt.TargetFaction, pkt.TargetUnitIndex);
                        if (newTarget == null) return false;

                        var cardAry = actor.cardSlotDetail.cardAry;
                        if (cardAry != null && pkt.SlotOrder >= 0 && pkt.SlotOrder < cardAry.Count && cardAry[pkt.SlotOrder] != null)
                        {
                            var playing = cardAry[pkt.SlotOrder];
                            playing.target = newTarget;
                            playing.targetSlotOrder = pkt.TargetSlotOrder;
                            RefreshBattleTargetingUi(actor);
                            return true;
                        }
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ApplyCardActionLocally warning: {ex.Message}");
            }
            finally
            {
                IsApplyingRemoteCardAction = false;
            }

            return false;
        }

        private static void EquipSlotInternal(
            BattleUnitModel actor,
            int slotOrder,
            BattleDiceCardModel card,
            BattleUnitModel target,
            int targetSlot)
        {
            if (IsApplyingRemoteCardAction && actor != null && card != null && actor.cardSlotDetail != null)
            {
                // Host already validated PlayPoint authoritatively; ensure Client never rejects a
                // synced card with "Error Spending Card Cost" due to minor local PlayPoint drift.
                int neededCost = card.GetCost();
                if (neededCost > 0 && actor.cardSlotDetail.PlayPoint < neededCost)
                {
                    actor.cardSlotDetail.SetPlayPoint(neededCost);
                }
            }

            int prevOrder = actor.cardOrder;
            actor.cardOrder = slotOrder;
            actor.cardSlotDetail.AddCard(card, target, targetSlot, isEnemyAuto: false);
            actor.cardOrder = prevOrder;

            RefreshUnitSpeedDiceUi(actor, slotOrder);
        }

        private static void UnequipSlotInternal(BattleUnitModel actor, int slotOrder)
        {
            if (actor == null || actor.cardSlotDetail == null || actor.cardSlotDetail.cardAry == null) return;
            if (slotOrder < 0 || slotOrder >= actor.cardSlotDetail.cardAry.Count) return;

            var existing = actor.cardSlotDetail.cardAry[slotOrder];
            if (existing == null) return;

            // Prefer the SpeedDiceUI's built-in EmptySpeedDiceSlot if available so cost/hand/UI stay exact
            var diceUi = GetSpeedDiceUi(actor, slotOrder);
            if (diceUi != null)
            {
                var emptyMethod = AccessTools.Method(typeof(SpeedDiceUI), "EmptySpeedDiceSlot");
                if (emptyMethod != null)
                {
                    emptyMethod.Invoke(diceUi, null);
                    return;
                }
            }

            // Fallback: return card and refund reserved cost manually
            if (existing.card != null)
            {
                actor.allyCardDetail?.ReturnCardToHand(existing.card);
                actor.cardSlotDetail.RecoverPlayPoint(existing.card.GetCost());
            }
            actor.cardSlotDetail.cardAry[slotOrder] = null;
        }

        public static void RefreshUnitSpeedDiceUi(BattleUnitModel actor, int slotOrder)
        {
            try
            {
                var diceUi = GetSpeedDiceUi(actor, slotOrder);
                if (diceUi != null)
                {
                    diceUi.SetLightOn(true);
                }
            }
            catch { }
        }

        public static void RefreshBattleTargetingUi(BattleUnitModel affectedActor = null)
        {
            try
            {
                var bmUi = BattleManagerUI.Instance;
                if (bmUi == null) return;

                if (bmUi.ui_TargetArrow != null)
                {
                    bmUi.ui_TargetArrow.UpdateTargetList();
                }

                // Never call UpdateCardList() when another player's unit changed, or while the local player
                // is actively targeting with a selected card — UpdateCardList() calls SetSelectedCardUI(null)
                // and cancels the local player's card selection!
                var handUi = bmUi.ui_unitCardsInHand;
                if (handUi != null && handUi.IsActivated())
                {
                    bool actorMatchesSelected = affectedActor == null || ReferenceEquals(handUi.SelectedModel, affectedActor);
                    if (actorMatchesSelected && !handUi.IsCardSelected())
                    {
                        handUi.UpdateCardList();
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] RefreshBattleTargetingUi warning: {ex.Message}");
            }
        }

        private static SpeedDiceUI GetSpeedDiceUi(BattleUnitModel actor, int slotOrder)
        {
            if (actor == null || actor.view == null || actor.view.speedDiceSetterUI == null) return null;
            try
            {
                return actor.view.speedDiceSetterUI.GetSpeedDiceByIndex(slotOrder);
            }
            catch
            {
                return null;
            }
        }

        private static int FindHandIndex(BattleUnitModel actor, BattleDiceCardModel card)
        {
            var hand = actor.allyCardDetail?.GetHand();
            if (hand == null || card == null) return -1;
            for (int i = 0; i < hand.Count; i++)
            {
                if (ReferenceEquals(hand[i], card)) return i;
            }
            return -1;
        }

        private static BattleDiceCardModel ResolveCardFromHand(
            BattleUnitModel actor,
            int handIndex,
            string packageId,
            int cardId)
        {
            var hand = actor.allyCardDetail?.GetHand();
            if (hand != null)
            {
                if (handIndex >= 0 && handIndex < hand.Count)
                {
                    var byIdx = hand[handIndex];
                    if (byIdx != null && CardIdMatches(byIdx.GetID(), packageId, cardId))
                    {
                        return byIdx;
                    }
                }

                for (int i = 0; i < hand.Count; i++)
                {
                    if (hand[i] != null && CardIdMatches(hand[i].GetID(), packageId, cardId))
                    {
                        return hand[i];
                    }
                }
            }

            // Phase 5: Also resolve Personal E.G.O cards from BattlePersonalEgoCardDetail
            var egoHand = actor.personalEgoDetail?.GetHand();
            if (egoHand != null)
            {
                for (int i = 0; i < egoHand.Count; i++)
                {
                    if (egoHand[i] != null && CardIdMatches(egoHand[i].GetID(), packageId, cardId))
                    {
                        return egoHand[i];
                    }
                }
            }

            return null;
        }

        private static bool CardIdMatches(LorId lorId, string packageId, int cardId)
        {
            if (lorId == null) return false;
            return lorId.id == cardId &&
                   string.Equals(lorId.packageId ?? "", packageId ?? "", StringComparison.Ordinal);
        }

        private static bool MatchesPlayingCard(BattlePlayingCardDataInUnitModel playing, BattleSlotAssignmentDto dto)
        {
            if (playing == null || playing.card == null || dto == null) return false;
            if (!CardIdMatches(playing.card.GetID(), dto.CardPackageId, dto.CardId)) return false;
            int targetFaction = playing.target != null ? (int)playing.target.faction : -1;
            int targetIndex = playing.target != null ? playing.target.index : -1;
            return targetFaction == dto.TargetFaction &&
                   targetIndex == dto.TargetUnitIndex &&
                   playing.targetSlotOrder == dto.TargetSlotOrder;
        }

        private static bool IsActionAlreadyMatchingLocalState(BattleUnitModel actor, BattleCardActionPacket pkt)
        {
            if (actor == null || actor.cardSlotDetail == null || actor.cardSlotDetail.cardAry == null) return false;
            if (pkt.SlotOrder < 0 || pkt.SlotOrder >= actor.cardSlotDetail.cardAry.Count) return false;

            var existing = actor.cardSlotDetail.cardAry[pkt.SlotOrder];
            if (pkt.ActionType == BattleCardActionType.Unequip)
            {
                return existing == null;
            }
            if (pkt.ActionType == BattleCardActionType.Equip)
            {
                if (existing == null || existing.card == null || existing.target == null) return false;
                return CardIdMatches(existing.card.GetID(), pkt.CardPackageId, pkt.CardId) &&
                       (int)existing.target.faction == pkt.TargetFaction &&
                       existing.target.index == pkt.TargetUnitIndex &&
                       existing.targetSlotOrder == pkt.TargetSlotOrder;
            }
            if (pkt.ActionType == BattleCardActionType.SwitchTarget)
            {
                if (existing == null || existing.target == null) return false;
                return (int)existing.target.faction == pkt.TargetFaction &&
                       existing.target.index == pkt.TargetUnitIndex &&
                       existing.targetSlotOrder == pkt.TargetSlotOrder;
            }
            return false;
        }

        private static bool IsPlayerHost(string playerId)
        {
            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                if (CoopSessionState.Players[i].IsHost)
                {
                    return string.Equals(CoopSessionState.Players[i].PlayerId, playerId, StringComparison.Ordinal);
                }
            }
            return CoopSessionState.Role == CoopRole.Host &&
                   string.Equals(playerId, CoopSessionState.LocalPlayerId, StringComparison.Ordinal);
        }

        private static LobbyPlayerState FindLobbyPlayer(string playerId)
        {
            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                if (string.Equals(CoopSessionState.Players[i].PlayerId, playerId, StringComparison.Ordinal))
                {
                    return CoopSessionState.Players[i];
                }
            }
            return null;
        }

        private static long MakeSlotKey(int unitIndex, int slotOrder)
        {
            return ((long)unitIndex << 32) | (uint)slotOrder;
        }
    }
}
