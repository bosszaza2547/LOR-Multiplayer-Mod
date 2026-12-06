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
    /// Host-authoritative synchronization of per-round battle state:
    /// - Speed Dice roll results for every Player and Enemy unit
    /// - Drawn cards in hand for every Librarian unit
    /// - Enemy card & target assignments
    /// Eliminates desync caused by background UnityEngine.Random calls (SFX/VFX/UI).
    /// </summary>
    public static class BattleRoundStateSyncService
    {
        private static readonly AccessTools.FieldRef<BattleAllyCardDetail, List<BattleDiceCardModel>> CardInHandRef =
            AccessTools.FieldRefAccess<BattleAllyCardDetail, List<BattleDiceCardModel>>("_cardInHand");
        private static readonly AccessTools.FieldRef<BattleAllyCardDetail, List<BattleDiceCardModel>> CardInDeckRef =
            AccessTools.FieldRefAccess<BattleAllyCardDetail, List<BattleDiceCardModel>>("_cardInDeck");
        private static readonly AccessTools.FieldRef<BattleAllyCardDetail, List<BattleDiceCardModel>> CardInDiscardedRef =
            AccessTools.FieldRefAccess<BattleAllyCardDetail, List<BattleDiceCardModel>>("_cardInDiscarded");

        private static readonly Queue<BattleRoundStateSyncPacket> PendingRoundStates =
            new Queue<BattleRoundStateSyncPacket>();
        private static int _lastHostBroadcastRound = -1;
        private static int _lastClientAppliedRound = -1;

        public static bool HasPendingRoundState => PendingRoundStates.Count > 0;

        public static void Reset()
        {
            PendingRoundStates.Clear();
            _lastHostBroadcastRound = -1;
            _lastClientAppliedRound = -1;
        }

        public static void HostCaptureAndBroadcastRoundState()
        {
            if (CoopSessionState.Role != CoopRole.Host) return;
            var stage = StageController.Instance;
            var bom = BattleObjectManager.instance;
            if (stage == null || bom == null) return;

            int round = stage.RoundTurn;
            if (_lastHostBroadcastRound == round) return;
            _lastHostBroadcastRound = round;

            var pkt = new BattleRoundStateSyncPacket { RoundTurn = round };

            CaptureFactionUnits(bom, Faction.Player, pkt, includeHand: true);
            CaptureFactionUnits(bom, Faction.Enemy, pkt, includeHand: false);
            CaptureEnemyCardSlots(bom, pkt);

            CoopLobbyManager.HostBroadcast(PacketType.BattleRoundStateSync, PacketSerializer.Serialize(pkt));
        }

        /// <summary>
        /// Broadcasts Host's authoritative librarian hand cards mid-round (e.g. after Purple Tear
        /// Stance Change or any instant-use card that redraws/shuffles hand during Card Selection).
        /// </summary>
        public static void HostBroadcastMidRoundHandRefresh()
        {
            if (CoopSessionState.Role != CoopRole.Host) return;
            var stage = StageController.Instance;
            var bom = BattleObjectManager.instance;
            if (stage == null || bom == null) return;

            var pkt = new BattleRoundStateSyncPacket
            {
                RoundTurn = stage.RoundTurn,
                IsMidRoundHandRefresh = true
            };

            CaptureFactionUnits(bom, Faction.Player, pkt, includeHand: true);
            CoopLobbyManager.HostBroadcast(PacketType.BattleRoundStateSync, PacketSerializer.Serialize(pkt));
        }

        public static void ClientReceiveRoundState(BattleRoundStateSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;
            PendingRoundStates.Enqueue(pkt);
            TryApplyPendingRoundStateOnClient();
        }

        public static void TickClient()
        {
            if (CoopSessionState.Role != CoopRole.Client) return;
            if (PendingRoundStates.Count > 0)
            {
                TryApplyPendingRoundStateOnClient();
            }
        }

        private static void TryApplyPendingRoundStateOnClient()
        {
            if (PendingRoundStates.Count == 0) return;
            var stage = StageController.Instance;
            var bom = BattleObjectManager.instance;
            if (stage == null || bom == null || stage.State != StageController.StageState.Battle) return;

            while (PendingRoundStates.Count > 0)
            {
                var pkt = PendingRoundStates.Peek();
                if (pkt.RoundTurn < stage.RoundTurn)
                {
                    PendingRoundStates.Dequeue();
                    continue;
                }

                if (stage.RoundTurn < pkt.RoundTurn) return;

                // Apply once Client reaches ApplyLibrarianCardPhase (after local draw/roll/enemy-apply finished)
                if (stage.Phase != StageController.StagePhase.ApplyLibrarianCardPhase) return;

                PendingRoundStates.Dequeue();
                if (pkt.IsMidRoundHandRefresh)
                {
                    try
                    {
                        ApplyMidRoundHandOnly(bom, pkt.Units);
                        var handUi = BattleManagerUI.Instance != null ? BattleManagerUI.Instance.ui_unitCardsInHand : null;
                        if (handUi != null && handUi.SelectedModel != null)
                        {
                            handUi.UpdateCardList();
                        }
                        BattleCardSyncService.RefreshBattleTargetingUi();
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[RuinaSimpleCoop] ApplyMidRoundHandOnly warning: {ex.Message}");
                    }
                    continue;
                }

                if (_lastClientAppliedRound == pkt.RoundTurn) continue;
                _lastClientAppliedRound = pkt.RoundTurn;

                try
                {
                    ApplyUnitStates(bom, pkt.Units);
                    ApplyEnemyCardSlots(bom, pkt.EnemyCards);
                    BattleCardSyncService.FlushPendingClientCardActions();
                    BattleCardSyncService.RefreshBattleTargetingUi();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[RuinaSimpleCoop] TryApplyPendingRoundStateOnClient warning: {ex.Message}");
                }
            }
        }

        private static void CaptureFactionUnits(
            BattleObjectManager bom,
            Faction faction,
            BattleRoundStateSyncPacket pkt,
            bool includeHand)
        {
            var units = bom.GetList(faction);
            if (units == null) return;

            for (int u = 0; u < units.Count; u++)
            {
                var unit = units[u];
                if (unit == null) continue;

                var dto = new UnitRoundStateDto
                {
                    Faction = (int)faction,
                    UnitIndex = unit.index,
                    HasStats = true,
                    Hp = Mathf.RoundToInt(unit.hp),
                    BreakGauge = unit.breakDetail != null ? unit.breakDetail.breakGauge : 0,
                    PlayPoint = unit.cardSlotDetail != null ? unit.cardSlotDetail.PlayPoint : 0,
                    EmotionLevel = unit.emotionDetail != null ? unit.emotionDetail.EmotionLevel : 0,
                    IsDead = unit.IsDead()
                };

                if (unit.speedDiceResult != null)
                {
                    for (int s = 0; s < unit.speedDiceResult.Count; s++)
                    {
                        dto.SpeedValues.Add(unit.speedDiceResult[s] != null ? unit.speedDiceResult[s].value : 1);
                    }
                }

                if (includeHand && unit.allyCardDetail != null)
                {
                    var hand = unit.allyCardDetail.GetHand();
                    if (hand != null)
                    {
                        for (int h = 0; h < hand.Count; h++)
                        {
                            var cid = hand[h] != null ? hand[h].GetID() : null;
                            if (cid != null)
                            {
                                dto.HandCardIds.Add(cid.id);
                                dto.HandCardPackageIds.Add(cid.packageId ?? "");
                            }
                        }
                    }
                }

                pkt.Units.Add(dto);
            }
        }

        private static void CaptureEnemyCardSlots(BattleObjectManager bom, BattleRoundStateSyncPacket pkt)
        {
            var enemies = bom.GetAliveList(Faction.Enemy);
            if (enemies == null) return;

            for (int e = 0; e < enemies.Count; e++)
            {
                var enemy = enemies[e];
                if (enemy == null || enemy.cardSlotDetail == null || enemy.cardSlotDetail.cardAry == null) continue;

                var ary = enemy.cardSlotDetail.cardAry;
                for (int s = 0; s < ary.Count; s++)
                {
                    var playing = ary[s];
                    if (playing == null || playing.card == null) continue;

                    var cid = playing.card.GetID();
                    pkt.EnemyCards.Add(new EnemyCardSlotDto
                    {
                        EnemyUnitIndex = enemy.index,
                        SlotOrder = s,
                        CardId = cid != null ? cid.id : -1,
                        CardPackageId = cid != null ? (cid.packageId ?? "") : "",
                        TargetFaction = playing.target != null ? (int)playing.target.faction : (int)Faction.Player,
                        TargetUnitIndex = playing.target != null ? playing.target.index : -1,
                        TargetSlotOrder = playing.targetSlotOrder
                    });
                }
            }
        }

        private static void ApplyMidRoundHandOnly(BattleObjectManager bom, List<UnitRoundStateDto> units)
        {
            if (units == null) return;

            for (int i = 0; i < units.Count; i++)
            {
                var dto = units[i];
                if ((Faction)dto.Faction != Faction.Player) continue;
                var unit = bom.GetUnitWithIndex(Faction.Player, dto.UnitIndex);
                if (unit == null || unit.IsDead() || unit.allyCardDetail == null) continue;

                if (dto.HandCardIds != null && dto.HandCardIds.Count > 0)
                {
                    ReconcileHandCards(unit, dto.HandCardIds, dto.HandCardPackageIds);
                }
            }
        }

        private static void ApplyUnitStates(BattleObjectManager bom, List<UnitRoundStateDto> units)
        {
            if (units == null) return;

            for (int i = 0; i < units.Count; i++)
            {
                var dto = units[i];
                var unit = bom.GetUnitWithIndex((Faction)dto.Faction, dto.UnitIndex);
                if (unit == null) continue;

                // 0. Reconcile HP / Stagger / Light / Emotion / Death to match Host authoritatively
                if (dto.HasStats)
                {
                    if (dto.IsDead && !unit.IsDead())
                    {
                        unit.Die();
                        continue;
                    }

                    if (!unit.IsDead())
                    {
                        if (Mathf.RoundToInt(unit.hp) != dto.Hp)
                        {
                            unit.SetHp(dto.Hp);
                        }
                        if (unit.breakDetail != null && unit.breakDetail.breakGauge != dto.BreakGauge)
                        {
                            unit.breakDetail.breakGauge = dto.BreakGauge;
                        }
                        if (unit.cardSlotDetail != null && unit.cardSlotDetail.PlayPoint != dto.PlayPoint)
                        {
                            unit.cardSlotDetail.SetPlayPoint(dto.PlayPoint);
                        }
                        if (unit.emotionDetail != null && unit.emotionDetail.EmotionLevel != dto.EmotionLevel)
                        {
                            unit.emotionDetail.SetEmotionLevel(dto.EmotionLevel);
                        }
                    }
                }

                if (unit.IsDead()) continue;

                // 1. Overwrite Speed Dice roll values & update UI
                if (unit.speedDiceResult != null && dto.SpeedValues != null)
                {
                    int count = Math.Min(unit.speedDiceResult.Count, dto.SpeedValues.Count);
                    for (int s = 0; s < count; s++)
                    {
                        if (unit.speedDiceResult[s] != null)
                        {
                            unit.speedDiceResult[s].value = dto.SpeedValues[s];
                        }
                    }

                    if (unit.view != null && unit.view.speedDiceSetterUI != null)
                    {
                        unit.view.speedDiceSetterUI.SetSpeedDicesAfterRoll(unit.speedDiceResult);
                    }
                }

                // 2. Reconcile Librarian hand cards to match Host exactly
                if ((Faction)dto.Faction == Faction.Player && unit.allyCardDetail != null && dto.HandCardIds != null && dto.HandCardIds.Count > 0)
                {
                    ReconcileHandCards(unit, dto.HandCardIds, dto.HandCardPackageIds);
                }
            }
        }

        private static void ReconcileHandCards(BattleUnitModel unit, List<int> desiredIds, List<string> desiredPackages)
        {
            var detail = unit.allyCardDetail;
            if (detail == null || CardInHandRef == null || CardInDeckRef == null) return;

            var hand = CardInHandRef(detail);
            var deck = CardInDeckRef(detail);
            var discarded = CardInDiscardedRef != null ? CardInDiscardedRef(detail) : null;
            if (hand == null || deck == null) return;

            // Pool all currently available cards (hand + deck + discarded) so we preserve existing BattleDiceCardModel instances
            var pool = new List<BattleDiceCardModel>(hand.Count + deck.Count);
            pool.AddRange(hand);
            pool.AddRange(deck);
            if (discarded != null) pool.AddRange(discarded);

            var newHand = new List<BattleDiceCardModel>(desiredIds.Count);
            for (int i = 0; i < desiredIds.Count; i++)
            {
                int id = desiredIds[i];
                string pkg = desiredPackages != null && i < desiredPackages.Count ? (desiredPackages[i] ?? "") : "";

                BattleDiceCardModel match = null;
                for (int p = 0; p < pool.Count; p++)
                {
                    var c = pool[p];
                    var cid = c != null ? c.GetID() : null;
                    if (cid != null && cid.id == id && string.Equals(cid.packageId ?? "", pkg, StringComparison.Ordinal))
                    {
                        match = c;
                        pool.RemoveAt(p);
                        break;
                    }
                }

                if (match == null)
                {
                    var lorId = string.IsNullOrEmpty(pkg) ? new LorId(id) : new LorId(pkg, id);
                    var xmlInfo = ItemXmlDataList.instance?.GetCardItem(lorId);
                    if (xmlInfo != null)
                    {
                        match = BattleDiceCardModel.CreatePlayingCard(xmlInfo);
                        match.owner = unit;
                    }
                }

                if (match != null)
                {
                    newHand.Add(match);
                }
            }

            hand.Clear();
            hand.AddRange(newHand);

            // Put any remaining non-discarded cards back into deck
            deck.Clear();
            for (int p = 0; p < pool.Count; p++)
            {
                if (discarded == null || !discarded.Contains(pool[p]))
                {
                    deck.Add(pool[p]);
                }
            }
        }

        private static void ApplyEnemyCardSlots(BattleObjectManager bom, List<EnemyCardSlotDto> enemyCards)
        {
            if (enemyCards == null) return;

            var enemies = bom.GetAliveList(Faction.Enemy);
            if (enemies != null)
            {
                for (int e = 0; e < enemies.Count; e++)
                {
                    var enemy = enemies[e];
                    if (enemy?.cardSlotDetail?.cardAry == null) continue;
                    for (int s = 0; s < enemy.cardSlotDetail.cardAry.Count; s++)
                    {
                        enemy.cardSlotDetail.cardAry[s] = null;
                    }
                }
            }

            for (int i = 0; i < enemyCards.Count; i++)
            {
                var dto = enemyCards[i];
                var enemy = bom.GetUnitWithIndex(Faction.Enemy, dto.EnemyUnitIndex);
                var target = bom.GetUnitWithIndex((Faction)dto.TargetFaction, dto.TargetUnitIndex);
                if (enemy == null || target == null || enemy.cardSlotDetail == null) continue;

                var lorId = string.IsNullOrEmpty(dto.CardPackageId) ? new LorId(dto.CardId) : new LorId(dto.CardPackageId, dto.CardId);
                BattleDiceCardModel card = null;

                var enemyHand = enemy.allyCardDetail?.GetHand();
                if (enemyHand != null)
                {
                    for (int h = 0; h < enemyHand.Count; h++)
                    {
                        var cid = enemyHand[h]?.GetID();
                        if (cid != null && cid.id == lorId.id && string.Equals(cid.packageId ?? "", lorId.packageId ?? "", StringComparison.Ordinal))
                        {
                            card = enemyHand[h];
                            break;
                        }
                    }
                }

                if (card == null)
                {
                    var xmlInfo = ItemXmlDataList.instance?.GetCardItem(lorId);
                    if (xmlInfo != null)
                    {
                        card = BattleDiceCardModel.CreatePlayingCard(xmlInfo);
                        card.owner = enemy;
                    }
                }

                if (card != null)
                {
                    int prevOrder = enemy.cardOrder;
                    enemy.cardOrder = dto.SlotOrder;
                    enemy.cardSlotDetail.AddCard(card, target, dto.TargetSlotOrder, isEnemyAuto: true);
                    enemy.cardOrder = prevOrder;
                }
            }
        }
    }
}
