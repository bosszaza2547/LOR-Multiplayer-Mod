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
    /// Layer 3 of Full Combat Lockstep Sync:
    /// Post-Action / Post-Clash micro-reconciliation of HP, BreakGauge, BreakLife, PlayPoint, IsDead, and KeywordBufs.
    /// Runs after every Clash (OnEndParrying), One-Side Attack (OnEndOneSideAction), and Mass Attack (OnEndFarAreaPlay).
    /// </summary>
    public static class BattlePostActionSyncService
    {
        public const float PostActionWaitTimeoutSeconds = 0.25f;

        private static readonly Dictionary<long, BattlePostActionSyncPacket> PendingSnapshots =
            new Dictionary<long, BattlePostActionSyncPacket>();
        private static readonly HashSet<long> AppliedKeys = new HashSet<long>();

        private static int _clientLastCompletedRound = -1;
        private static int _clientLastCompletedActionSeq = -1;
        private static long _waitingKey = -1;
        private static float _waitingStartedAt;

        public static void Reset(int preserveAfterSessionId = int.MaxValue)
        {
            if (preserveAfterSessionId == int.MaxValue)
            {
                PendingSnapshots.Clear();
            }
            else
            {
                var toRemove = new List<long>();
                foreach (var kv in PendingSnapshots)
                {
                    if (kv.Value == null || kv.Value.BattleSessionId <= preserveAfterSessionId)
                    {
                        toRemove.Add(kv.Key);
                    }
                }
                for (int i = 0; i < toRemove.Count; i++)
                {
                    PendingSnapshots.Remove(toRemove[i]);
                }
            }

            AppliedKeys.Clear();
            _clientLastCompletedRound = -1;
            _clientLastCompletedActionSeq = -1;
            _waitingKey = -1;
            _waitingStartedAt = 0f;
        }

        public static void OnRoundStarted(int roundTurn)
        {
            var stale = new List<long>();
            foreach (var kv in PendingSnapshots)
            {
                if (kv.Value == null || kv.Value.RoundTurn < roundTurn)
                {
                    stale.Add(kv.Key);
                }
            }
            for (int i = 0; i < stale.Count; i++)
            {
                PendingSnapshots.Remove(stale[i]);
            }

            AppliedKeys.Clear();
            _clientLastCompletedRound = -1;
            _clientLastCompletedActionSeq = -1;
            _waitingKey = -1;
            _waitingStartedAt = 0f;
        }

        public static void HostCaptureAndBroadcastPostAction()
        {
            if (CoopSessionState.Role != CoopRole.Host || !BattleTurnSyncService.IsBattleActive) return;

            var stage = StageController.Instance;
            var bom = BattleObjectManager.instance;
            if (stage == null || bom == null) return;

            int round = stage.RoundTurn;
            int actionSeq = BattleActionQueueSyncService.CurrentActionSeq;
            if (actionSeq <= 0) return;

            var pkt = new BattlePostActionSyncPacket
            {
                BattleSessionId = StageSync.StageSyncService.CurrentBattleSessionId,
                RoundTurn = round,
                ActionSeq = actionSeq
            };

            CaptureFaction(bom, Faction.Player, pkt.Units);
            CaptureFaction(bom, Faction.Enemy, pkt.Units);

            CoopLobbyManager.HostBroadcast(PacketType.BattlePostActionSync, PacketSerializer.Serialize(pkt));
        }

        public static void ClientReceivePostAction(BattlePostActionSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;

            int activeSessionId = StageSync.StageSyncService.CurrentBattleSessionId;
            if (activeSessionId > 0 && pkt.BattleSessionId > 0 && pkt.BattleSessionId < activeSessionId)
            {
                return;
            }

            long key = MakeKey(pkt.RoundTurn, pkt.ActionSeq);
            if (AppliedKeys.Contains(key)) return;

            PendingSnapshots[key] = pkt;

            // If Client already finished this action (e.g. currently playing Rencounter animation), apply immediately
            if (_clientLastCompletedRound == pkt.RoundTurn && _clientLastCompletedActionSeq >= pkt.ActionSeq)
            {
                TryApplyKey(key);
            }
        }

        public static void ClientOnActionEnded()
        {
            if (CoopSessionState.Role != CoopRole.Client || !BattleTurnSyncService.IsBattleActive) return;

            var stage = StageController.Instance;
            if (stage == null) return;

            int round = stage.RoundTurn;
            int actionSeq = BattleActionQueueSyncService.CurrentActionSeq;
            if (actionSeq <= 0) return;

            _clientLastCompletedRound = round;
            _clientLastCompletedActionSeq = actionSeq;

            long key = MakeKey(round, actionSeq);
            TryApplyKey(key);
        }

        /// <summary>
        /// Called right before Client dispatches the next action in SetCurrentDiceActionPhase.
        /// Ensures the previous action's Host snapshot is applied before starting the next action,
        /// with a short 250ms timeout fallback so Client never softlocks.
        /// </summary>
        internal static bool ClientShouldWaitBeforeNextAction(int roundTurn, int previousActionSeq)
        {
            if (CoopSessionState.Role != CoopRole.Client || previousActionSeq <= 0) return false;

            long key = MakeKey(roundTurn, previousActionSeq);
            if (AppliedKeys.Contains(key)) return false;

            if (TryApplyKey(key))
            {
                _waitingKey = -1;
                return false;
            }

            if (_waitingKey != key)
            {
                _waitingKey = key;
                _waitingStartedAt = Time.realtimeSinceStartup;
            }

            if (Time.realtimeSinceStartup - _waitingStartedAt < PostActionWaitTimeoutSeconds)
            {
                return true;
            }

            // Timeout fallback: proceed without blocking
            AppliedKeys.Add(key);
            _waitingKey = -1;
            return false;
        }

        private static bool TryApplyKey(long key)
        {
            if (!PendingSnapshots.TryGetValue(key, out var pkt) || pkt == null)
            {
                return false;
            }

            PendingSnapshots.Remove(key);
            AppliedKeys.Add(key);

            int activeSessionId = StageSync.StageSyncService.CurrentBattleSessionId;
            if (activeSessionId > 0 && pkt.BattleSessionId > 0 && pkt.BattleSessionId != activeSessionId)
            {
                return true;
            }

            ApplySnapshot(pkt);
            return true;
        }

        private static void CaptureFaction(BattleObjectManager bom, Faction faction, List<UnitCombatStateDto> dest)
        {
            var units = bom.GetList(faction);
            if (units == null) return;

            for (int i = 0; i < units.Count; i++)
            {
                var unit = units[i];
                if (unit == null) continue;

                var dto = new UnitCombatStateDto
                {
                    Faction = (int)faction,
                    UnitIndex = unit.index,
                    Hp = Mathf.RoundToInt(unit.hp),
                    BreakGauge = unit.breakDetail != null ? unit.breakDetail.breakGauge : 0,
                    BreakLife = unit.breakDetail != null ? unit.breakDetail.breakLife : 0,
                    PlayPoint = unit.cardSlotDetail != null ? unit.cardSlotDetail.PlayPoint : 0,
                    IsDead = unit.IsDead()
                };

                var activeBufs = unit.bufListDetail?.GetActivatedBufList();
                if (activeBufs != null)
                {
                    for (int b = 0; b < activeBufs.Count; b++)
                    {
                        var buf = activeBufs[b];
                        if (buf == null || buf.IsDestroyed() || buf.bufType == KeywordBuf.None || buf.stack <= 0) continue;
                        dto.KeywordBufs.Add(new UnitKeywordBufDto
                        {
                            BufType = (int)buf.bufType,
                            Stack = buf.stack
                        });
                    }
                }

                dest.Add(dto);
            }
        }

        private static void ApplySnapshot(BattlePostActionSyncPacket pkt)
        {
            var bom = BattleObjectManager.instance;
            if (bom == null || pkt.Units == null) return;

            bool anyChanged = false;

            for (int i = 0; i < pkt.Units.Count; i++)
            {
                var dto = pkt.Units[i];
                if (dto == null) continue;

                var unit = bom.GetUnitWithIndex((Faction)dto.Faction, dto.UnitIndex);
                if (unit == null) continue;

                try
                {
                    if (dto.IsDead && !unit.IsDead())
                    {
                        if (unit.cardSlotDetail?.cardAry != null)
                        {
                            for (int s = 0; s < unit.cardSlotDetail.cardAry.Count; s++)
                            {
                                unit.cardSlotDetail.cardAry[s] = null;
                            }
                        }
                        unit.SetHp(0);
                        unit.Die();
                        unit.view?.EnableView(false);
                        anyChanged = true;
                        continue;
                    }

                    if (!dto.IsDead && unit.IsDead())
                    {
                        unit.Revive(Math.Max(1, dto.Hp));
                        unit.view?.EnableView(true);
                        anyChanged = true;
                    }

                    if (!unit.IsDead())
                    {
                        if (Mathf.RoundToInt(unit.hp) != dto.Hp)
                        {
                            unit.SetHp(dto.Hp);
                            anyChanged = true;
                        }

                        if (unit.breakDetail != null)
                        {
                            if (unit.breakDetail.breakGauge != dto.BreakGauge)
                            {
                                unit.breakDetail.breakGauge = dto.BreakGauge;
                                anyChanged = true;
                            }
                            if (unit.breakDetail.breakLife != dto.BreakLife)
                            {
                                unit.breakDetail.breakLife = dto.BreakLife;
                                anyChanged = true;
                            }
                        }

                        if (unit.cardSlotDetail != null && unit.cardSlotDetail.PlayPoint != dto.PlayPoint)
                        {
                            unit.cardSlotDetail.SetPlayPoint(dto.PlayPoint);
                            anyChanged = true;
                        }

                        BattleRoundStateSyncService.ReconcileKeywordBufs(unit, dto.KeywordBufs);

                        try
                        {
                            unit.view?.unitBottomStatUI?.UpdateStatUI(
                                unit.hp,
                                unit.breakDetail != null ? unit.breakDetail.breakGauge : 0,
                                unit.bufListDetail?.GetBufUIDataList());
                        }
                        catch { }
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[RuinaSimpleCoop] PostActionSync unit reconcile warning: {ex.Message}");
                }
            }

            if (anyChanged)
            {
                try
                {
                    BattleManagerUI.Instance?.ui_unitListInfoSummary?.UpdateCharacterProfileAll();
                }
                catch { }
            }
        }

        private static long MakeKey(int roundTurn, int actionSeq)
        {
            return ((long)roundTurn << 32) | (uint)actionSeq;
        }
    }

    [HarmonyPatch(typeof(StageController))]
    public static class BattlePostActionPatches
    {
        [HarmonyPatch("OnEndParrying")]
        [HarmonyPostfix]
        public static void OnEndParrying_Postfix()
        {
            HandleActionEnded();
        }

        [HarmonyPatch("OnEndOneSideAction")]
        [HarmonyPostfix]
        public static void OnEndOneSideAction_Postfix()
        {
            HandleActionEnded();
        }

        [HarmonyPatch("OnEndFarAreaPlay")]
        [HarmonyPostfix]
        public static void OnEndFarAreaPlay_Postfix()
        {
            HandleActionEnded();
        }

        private static void HandleActionEnded()
        {
            if (CoopSessionState.Role == CoopRole.Offline) return;

            if (CoopSessionState.Role == CoopRole.Host)
            {
                BattlePostActionSyncService.HostCaptureAndBroadcastPostAction();
            }
            else if (CoopSessionState.Role == CoopRole.Client)
            {
                BattlePostActionSyncService.ClientOnActionEnded();
            }
        }
    }
}
