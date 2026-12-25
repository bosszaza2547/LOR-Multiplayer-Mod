using HarmonyLib;
using RuinaSimpleCoop.Core;
using UnityEngine;

namespace RuinaSimpleCoop.Features.BattleSync
{
    /// <summary>
    /// Harmony patches for StageController lifecycle:
    /// - RNG Seed synchronization at StartBattle / RoundStart / CombatStart
    /// - Battle speed (1x/2x) locked to Host
    /// - Host-only Turn Start (CompleteApplyingLibrarianCardPhase)
    /// - EndBattle / CloseBattleScene cleanup & Reconnect restoration
    /// </summary>
    [HarmonyPatch]
    public static class BattlePhasePatches
    {
        private static int _lastHostSeededRound = -1;
        private static int _lastClientSeededRound = -1;
        private static int _lastClientRanRoundStartSystem = -1;

        public static bool HasClientRunRoundStartSystem(int roundTurn)
        {
            return _lastClientRanRoundStartSystem == roundTurn;
        }

        [HarmonyPatch(typeof(StageController), nameof(StageController.StartBattle))]
        [HarmonyPrefix]
        public static void StartBattle_Prefix()
        {
            _lastHostSeededRound = -1;
            _lastClientSeededRound = -1;
            _lastClientRanRoundStartSystem = -1;

            if (CoopSessionState.Role == CoopRole.Offline) return;
            BattleTurnSyncService.OnBattleStarted();
        }

        [HarmonyPatch(typeof(StageController), "RoundStartPhase_System")]
        [HarmonyPrefix]
        public static bool RoundStartPhase_System_Prefix(StageController __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline || __instance == null) return true;

            int roundTurn = __instance.RoundTurn;

            if (CoopSessionState.Role == CoopRole.Host)
            {
                if (_lastHostSeededRound != roundTurn)
                {
                    // On Round 1, wait briefly for connected Clients to finish exiting Victory and enter the battle scene
                    if (roundTurn <= 1 && BattleTurnSyncService.IsHostWaitingForClientScenes(out _, out _))
                    {
                        return false;
                    }

                    _lastHostSeededRound = roundTurn;
                    int roundSeed = BattleRngAndSpeedService.HostGenerateAndBroadcastSeed(
                        Network.Packets.BattleSeedPhase.RoundStart,
                        roundTurn);
                    BattleDiceDeterminismService.OnRoundStarted(roundTurn, roundSeed);
                    BattleTurnSyncService.OnRoundStarted(roundTurn);
                }
                return true;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                if (_lastClientSeededRound == roundTurn)
                {
                    return true;
                }

                if (BattleRngAndSpeedService.ClientTryConsumeRoundSeed(roundTurn, out int roundSeed))
                {
                    _lastClientSeededRound = roundTurn;
                    BattleDiceDeterminismService.OnRoundStarted(roundTurn, roundSeed);
                    BattleTurnSyncService.OnRoundStarted(roundTurn);
                    return true;
                }

                // Hold RoundStartPhase_System until Host's RNG seed for this round arrives
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(StageController), "RoundStartPhase_System")]
        [HarmonyPostfix]
        public static void RoundStartPhase_System_Postfix(StageController __instance)
        {
            if (__instance == null) return;
            if (CoopSessionState.Role == CoopRole.Host && _lastHostSeededRound == __instance.RoundTurn)
            {
                BattleRoundStateSyncService.HostBroadcastPreRollStats();
                return;
            }
            if (CoopSessionState.Role == CoopRole.Client && _lastClientSeededRound == __instance.RoundTurn)
            {
                _lastClientRanRoundStartSystem = __instance.RoundTurn;
            }
        }

        [HarmonyPatch(typeof(StageController), "ApplyEnemyCardPhase")]
        [HarmonyPostfix]
        public static void ApplyEnemyCardPhase_Postfix()
        {
            if (CoopSessionState.Role == CoopRole.Host)
            {
                BattleRoundStateSyncService.HostCaptureAndBroadcastRoundState();
            }
        }

        [HarmonyPatch(typeof(StageController), nameof(StageController.StopSpeedDiceRoll))]
        [HarmonyPrefix]
        public static bool StopSpeedDiceRoll_Prefix()
        {
            if (CoopSessionState.Role == CoopRole.Offline) return true;

            if (CoopSessionState.Role == CoopRole.Host)
            {
                // Do not let Space/click advance out of RoundStartPhase_System before it has run
                // (e.g. while Host is waiting for Clients to finish loading into the battle scene).
                var sc = StageController.Instance;
                if (sc != null && sc.RoundTurn <= 1 && _lastHostSeededRound != sc.RoundTurn)
                {
                    return false;
                }
                BattleTurnSyncService.HostBroadcastRollDiceAction(0);
                return true;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                return BattleTurnSyncService.IsApplyingRollSync;
            }

            return true;
        }

        [HarmonyPatch(typeof(StageController), nameof(StageController.SkipRoundStartUI))]
        [HarmonyPrefix]
        public static bool SkipRoundStartUI_Prefix()
        {
            if (CoopSessionState.Role == CoopRole.Offline) return true;

            if (CoopSessionState.Role == CoopRole.Host)
            {
                BattleTurnSyncService.HostBroadcastRollDiceAction(1);
                return true;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                return BattleTurnSyncService.IsApplyingRollSync;
            }

            return true;
        }

        [HarmonyPatch(typeof(StageController), nameof(StageController.CompleteApplyingLibrarianCardPhase))]
        [HarmonyPrefix]
        public static bool CompleteApplyingLibrarianCardPhase_Prefix(StageController __instance, bool auto, out bool __state)
        {
            __state = __instance != null && __instance.Phase == StageController.StagePhase.ApplyLibrarianCardPhase;
            if (CoopSessionState.Role == CoopRole.Offline) return true;

            if (CoopSessionState.Role == CoopRole.Host)
            {
                // Do NOT broadcast in Prefix! Vanilla CompleteApplyingLibrarianCardPhase(false) aborts
                // if _bFirstInputEntered is still true, which previously sent TurnStart to Clients while
                // Host stayed in Card Selection (causing Client to jump 1 round ahead!).
                // Broadcast in Postfix ONLY when Host actually transitioned out of ApplyLibrarianCardPhase.
                return true;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                if (BattleTurnSyncService.IsApplyingTurnStart)
                {
                    return true;
                }

                CoopSessionState.StatusMessage = "Only Host can start the turn. Click READY to signal Host.";
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(StageController), nameof(StageController.CompleteApplyingLibrarianCardPhase))]
        [HarmonyPostfix]
        public static void CompleteApplyingLibrarianCardPhase_Postfix(StageController __instance, bool auto, bool __state)
        {
            if (CoopSessionState.Role != CoopRole.Host || !__state || __instance == null) return;
            if (__instance.Phase == StageController.StagePhase.ApplyLibrarianCardPhase) return;

            BattleTurnSyncService.HostBroadcastTurnStart(auto);
        }

        [HarmonyPatch(typeof(StageController), nameof(StageController.SetTimeLevel))]
        [HarmonyPrefix]
        public static bool SetTimeLevel_Prefix(int timeLevel)
        {
            if (CoopSessionState.Role == CoopRole.Offline) return true;

            if (CoopSessionState.Role == CoopRole.Host)
            {
                BattleRngAndSpeedService.HostBroadcastTimeLevel(timeLevel);
                return true;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                return BattleRngAndSpeedService.IsApplyingSpeedSync;
            }

            return true;
        }

        private static readonly System.Reflection.MethodInfo ApplyPlayerCardAutoMethod =
            AccessTools.Method(typeof(StageController), "ApplyPlayerCardAuto", new[] { typeof(BattleUnitModel), typeof(int) });
        private static readonly System.Reflection.MethodInfo UnEquipPlayerCardMethod =
            AccessTools.Method(typeof(StageController), "UnEquipPlayerCard", new[] { typeof(BattleUnitModel) });

        [HarmonyPatch(typeof(StageController), nameof(StageController.SetAutoCardForPlayer))]
        [HarmonyPrefix]
        public static bool SetAutoCardForPlayer_Prefix(StageController __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline || __instance == null) return true;
            if (__instance.Phase != StageController.StagePhase.ApplyLibrarianCardPhase) return false;

            var alive = BattleObjectManager.instance?.GetAliveList(Faction.Player);
            if (alive == null) return false;

            for (int u = 0; u < alive.Count; u++)
            {
                var unit = alive[u];
                if (unit == null || unit.IsDead() || !unit.IsControlable()) continue;
                if (!BattleCardSyncService.CanLocalPlayerControlBattleUnit(unit, out _)) continue;
                if (unit.speedDiceResult == null) continue;

                for (int idx = 0; idx < unit.speedDiceResult.Count; idx++)
                {
                    if (unit.speedDiceResult[idx] == null || unit.speedDiceResult[idx].breaked) continue;
                    var cardAry = unit.cardSlotDetail?.cardAry;
                    if (cardAry != null && idx < cardAry.Count && cardAry[idx] != null) continue;

                    unit.cardOrder = idx;
                    ApplyPlayerCardAutoMethod?.Invoke(__instance, new object[] { unit, idx });
                    BattleCardSyncService.RefreshUnitSpeedDiceUi(unit, idx);
                }
            }

            RefreshBattleActionUi();
            return false;
        }

        [HarmonyPatch(typeof(StageController), nameof(StageController.SetUnequipCardAll))]
        [HarmonyPrefix]
        public static bool SetUnequipCardAll_Prefix(StageController __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline || __instance == null) return true;
            if (BattleCardSyncService.IsApplyingRemoteCardAction) return true;
            if (__instance.Phase != StageController.StagePhase.ApplyLibrarianCardPhase) return false;

            var alive = BattleObjectManager.instance?.GetAliveList(Faction.Player);
            if (alive == null) return false;

            for (int u = 0; u < alive.Count; u++)
            {
                var unit = alive[u];
                if (unit == null || unit.IsDead() || !unit.IsControlable()) continue;
                if (!BattleCardSyncService.CanLocalPlayerControlBattleUnit(unit, out _)) continue;

                UnEquipPlayerCardMethod?.Invoke(__instance, new object[] { unit });
            }

            RefreshBattleActionUi();
            return false;
        }

        private static void RefreshBattleActionUi()
        {
            var ui = BattleManagerUI.Instance;
            if (ui == null) return;
            try
            {
                ui.ui_TargetArrow?.UpdateTargetList();
                ui.ui_emotionInfoBar?.UpdateCardsStateUI();
                ui.ui_unitInformation?.ReleaseSelectedCard();
                ui.ui_unitInformation?.CloseUnitInformation(true);
                ui.ui_unitCardsInHand?.SetToDefault();
                BattleUIInputController.Instance?.ResetCharacterCursor(false);
            }
            catch
            {
                // Ignore minor UI refresh exceptions
            }
        }

        [HarmonyPatch(typeof(BattleFinalEndUI), nameof(BattleFinalEndUI.OnSubmit))]
        [HarmonyPrefix]
        public static void BattleFinalEndUI_OnSubmit_Prefix()
        {
            if (CoopSessionState.Role != CoopRole.Host) return;
            BattleTurnSyncService.HostBroadcastRollDiceAction(2);
        }

        [HarmonyPatch(typeof(StageController), nameof(StageController.EndBattle))]
        [HarmonyPostfix]
        public static void EndBattle_Postfix()
        {
            _lastHostSeededRound = -1;
            _lastClientSeededRound = -1;
            _lastClientRanRoundStartSystem = -1;

            if (CoopSessionState.Role == CoopRole.Offline) return;
            BattleTurnSyncService.OnBattleEnded();
        }

        [HarmonyPatch(typeof(StageController), nameof(StageController.CloseBattleScene))]
        [HarmonyPostfix]
        public static void CloseBattleScene_Postfix()
        {
            _lastHostSeededRound = -1;
            _lastClientSeededRound = -1;
            _lastClientRanRoundStartSystem = -1;

            if (CoopSessionState.Role == CoopRole.Offline) return;
            BattleTurnSyncService.OnBattleEnded();
        }

        [HarmonyPatch(typeof(GameSceneManager), nameof(GameSceneManager.ActivateUIController))]
        [HarmonyPostfix]
        public static void ActivateUIController_Postfix()
        {
            if (CoopSessionState.Role == CoopRole.Offline) return;
            if (BattleTurnSyncService.IsBattleActive)
            {
                _lastHostSeededRound = -1;
                _lastClientSeededRound = -1;
                _lastClientRanRoundStartSystem = -1;
                BattleTurnSyncService.OnBattleEnded();
            }
        }
    }

    /// <summary>
    /// Isolates gameplay RNG (RandomUtil) from UnityEngine.Random during Co-op battles
    /// so frame-dependent VFX/SFX/particles on each machine cannot desync combat dice rolls.
    /// </summary>
    [HarmonyPatch(typeof(RandomUtil))]
    public static class BattleGameplayRngPatches
    {
        private static bool TryGetSyncedRng(out System.Random rng)
        {
            if (CoopSessionState.Role != CoopRole.Offline &&
                BattleTurnSyncService.IsBattleActive &&
                BattleRngAndSpeedService.TryGetGameplayRng(out rng))
            {
                return true;
            }
            rng = null;
            return false;
        }

        [HarmonyPatch(nameof(RandomUtil.Range), new[] { typeof(int), typeof(int) })]
        [HarmonyPrefix]
        public static bool Range_Prefix(int min, int max, ref int __result)
        {
            if (!TryGetSyncedRng(out var rng)) return true;
            if (max < min)
            {
                int tmp = min;
                min = max;
                max = tmp;
            }
            // RandomUtil.Range(min, max) is inclusive on both ends
            if (max == int.MaxValue)
            {
                __result = rng.Next(min, max);
            }
            else
            {
                __result = rng.Next(min, max + 1);
            }
            return false;
        }

        [HarmonyPatch(nameof(RandomUtil.RangeFloat), new[] { typeof(float), typeof(float) })]
        [HarmonyPrefix]
        public static bool RangeFloat_Prefix(float min, float max, ref float __result)
        {
            if (!TryGetSyncedRng(out var rng)) return true;
            __result = min + (float)rng.NextDouble() * (max - min);
            return false;
        }

        [HarmonyPatch(nameof(RandomUtil.SystemRange), new[] { typeof(int) })]
        [HarmonyPrefix]
        public static bool SystemRange_Prefix(int max, ref int __result)
        {
            if (!TryGetSyncedRng(out var rng)) return true;
            __result = max <= 0 ? 0 : rng.Next(0, max);
            return false;
        }

        [HarmonyPatch("get_valueForProb")]
        [HarmonyPrefix]
        public static bool ValueForProb_Prefix(ref float __result)
        {
            if (!TryGetSyncedRng(out var rng)) return true;
            __result = (float)rng.NextDouble();
            return false;
        }

        [HarmonyPatch("get_valueForRange")]
        [HarmonyPrefix]
        public static bool ValueForRange_Prefix(ref float __result)
        {
            if (!TryGetSyncedRng(out var rng)) return true;
            __result = (float)rng.NextDouble();
            return false;
        }
    }
}
