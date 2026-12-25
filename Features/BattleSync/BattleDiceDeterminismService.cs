using System;
using System.Collections.Generic;
using HarmonyLib;
using LOR_DiceSystem;
using RuinaSimpleCoop.Core;
using UnityEngine;

namespace RuinaSimpleCoop.Features.BattleSync
{
    /// <summary>
    /// Guarantees 100% identical Speed Dice and Combat Dice rolls between Host and Client
    /// using deterministic per-dice hashing keyed by (Seed, Wave, Round, Faction, Unit, Card, Slot, DiceIndex, Attempt).
    /// Completely immune to RNG stream drift caused by unrelated VFX/SFX/UI/Mod RandomUtil calls.
    /// </summary>
    public static class BattleDiceDeterminismService
    {
        private static readonly AccessTools.FieldRef<BattleDiceBehavior, int> DiceResultValueRef =
            AccessTools.FieldRefAccess<BattleDiceBehavior, int>("_diceResultValue");

        private static readonly Dictionary<ulong, int> CombatRollAttempts = new Dictionary<ulong, int>();

        public static int CurrentRoundSeed { get; private set; }
        public static int CurrentCombatSeed { get; private set; }
        public static int CurrentRoundTurn { get; private set; }
        public static bool HasRoundSeed { get; private set; }
        public static bool HasCombatSeed { get; private set; }

        public static void Reset()
        {
            CombatRollAttempts.Clear();
            CurrentRoundSeed = 0;
            CurrentCombatSeed = 0;
            CurrentRoundTurn = 0;
            HasRoundSeed = false;
            HasCombatSeed = false;
        }

        public static void OnRoundStarted(int roundTurn, int roundSeed)
        {
            CurrentRoundTurn = roundTurn;
            CurrentRoundSeed = roundSeed;
            HasRoundSeed = true;
            CombatRollAttempts.Clear();
        }

        public static void OnCombatStarted(int roundTurn, int combatSeed)
        {
            CurrentRoundTurn = roundTurn;
            CurrentCombatSeed = combatSeed;
            HasCombatSeed = true;
            CombatRollAttempts.Clear();
        }

        public static int ComputeSpeedDiceRoll(BattleUnitModel unit, int diceSlotIndex, int min, int max)
        {
            if (max <= min) return min;

            int wave = StageController.Instance != null ? StageController.Instance.CurrentWave : 0;
            int faction = unit != null ? (int)unit.faction : 0;
            int unitIndex = unit != null ? unit.index : 0;

            ulong h = HashMix(
                (ulong)(uint)CurrentRoundSeed,
                (ulong)(uint)wave,
                (ulong)(uint)CurrentRoundTurn,
                (ulong)(uint)faction,
                (ulong)(uint)unitIndex,
                (ulong)(uint)diceSlotIndex,
                0x53504444UL); // "SPDD"

            ulong span = (ulong)(long)(max - min) + 1UL;
            return min + (int)(h % span);
        }

        public static int ComputeCombatDiceRoll(BattleDiceBehavior dice, int min, int max)
        {
            if (max <= min) return min;

            int wave = StageController.Instance != null ? StageController.Instance.CurrentWave : 0;
            int round = StageController.Instance != null ? StageController.Instance.RoundTurn : CurrentRoundTurn;
            int faction = dice?.owner != null ? (int)dice.owner.faction : 0;
            int unitIndex = dice?.owner != null ? dice.owner.index : 0;

            var cardModel = dice?.card?.card;
            var cardLorId = cardModel != null ? cardModel.GetID() : null;
            int cardId = cardLorId != null ? cardLorId.id : 0;
            int slotOrder = dice?.card != null ? dice.card.slotOrder : 0;
            int diceIdx = dice != null ? dice.Index : 0;

            ulong key = HashMix(
                (ulong)(uint)wave,
                (ulong)(uint)round,
                (ulong)(uint)faction,
                (ulong)(uint)unitIndex,
                (ulong)(uint)cardId,
                (ulong)(uint)slotOrder,
                (ulong)(uint)diceIdx);

            CombatRollAttempts.TryGetValue(key, out int attempt);
            CombatRollAttempts[key] = attempt + 1;

            int seed = HasCombatSeed ? CurrentCombatSeed : CurrentRoundSeed;
            ulong h = HashMix(
                (ulong)(uint)seed,
                key,
                (ulong)(uint)attempt,
                (ulong)(uint)min,
                (ulong)(uint)max,
                0x434D4254UL, // "CMBT"
                0x9E3779B97F4A7C15UL);

            ulong span = (ulong)(long)(max - min) + 1UL;
            return min + (int)(h % span);
        }

        internal static void ApplyDeterministicCombatRoll(BattleDiceBehavior dice)
        {
            if (dice == null || DiceResultValueRef == null) return;
            if (CoopSessionState.Role == CoopRole.Offline || !BattleTurnSyncService.IsBattleActive) return;
            if (!HasCombatSeed && !HasRoundSeed) return;

            try
            {
                int min = dice.GetDiceMin();
                int max = dice.GetDiceMax();
                if (max < min)
                {
                    int tmp = min;
                    min = max;
                    max = tmp;
                }
                if (min < max)
                {
                    int rolled = ComputeCombatDiceRoll(dice, min, max);
                    DiceResultValueRef(dice) = rolled;
                    dice.UpdateDiceFinalValue();
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ApplyDeterministicCombatRoll warning: {ex.Message}");
            }
        }

        internal static void ApplyDeterministicSpeedRoll(BattleUnitModel unit, List<SpeedDice> result)
        {
            if (unit == null || result == null) return;
            if (CoopSessionState.Role == CoopRole.Offline || !BattleTurnSyncService.IsBattleActive) return;
            if (!HasRoundSeed) return;

            try
            {
                // Runs as Postfix on SpeedDiceRule.Roll (BEFORE BattleUnitModel.RollSpeedDice applies
                // breaked=0, Haste/Bind/Passive speed adders, vanilla breaked-first sorting, OnRollSpeedDice,
                // and SetSpeedDicesAfterRoll). Preserves Yujin's broken speed die and all speed modifiers!
                for (int i = 0; i < result.Count; i++)
                {
                    var sd = result[i];
                    if (sd == null || sd.breaked) continue;
                    int maxVal = sd.faces;
                    if (sd.min < maxVal)
                    {
                        sd.value = ComputeSpeedDiceRoll(unit, i, sd.min, maxVal);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ApplyDeterministicSpeedRoll warning: {ex.Message}");
            }
        }

        private static ulong HashMix(ulong a, ulong b, ulong c, ulong d, ulong e, ulong f, ulong g)
        {
            ulong h = 14695981039346656037UL;
            h = (h ^ a) * 1099511628211UL;
            h = (h ^ b) * 1099511628211UL;
            h = (h ^ c) * 1099511628211UL;
            h = (h ^ d) * 1099511628211UL;
            h = (h ^ e) * 1099511628211UL;
            h = (h ^ f) * 1099511628211UL;
            h = (h ^ g) * 1099511628211UL;
            // Final avalanche mix (SplitMix64)
            h ^= h >> 30;
            h *= 0xBF58476D1CE4E5B9UL;
            h ^= h >> 27;
            h *= 0x94D049BB133111EBUL;
            h ^= h >> 31;
            return h;
        }
    }

    [HarmonyPatch]
    public static class BattleDiceDeterminismPatches
    {
        [HarmonyPatch(typeof(BattleDiceBehavior), nameof(BattleDiceBehavior.RollDice))]
        [HarmonyPostfix]
        public static void BattleDiceBehavior_RollDice_Postfix(BattleDiceBehavior __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline || !BattleTurnSyncService.IsBattleActive) return;

            if (CoopSessionState.Role == CoopRole.Host)
            {
                BattleDiceDeterminismService.ApplyDeterministicCombatRoll(__instance);
                BattleCombatDiceStreamService.HostRecordAndBroadcastRoll(__instance);
                return;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                if (!BattleCombatDiceStreamService.ClientTryApplyHostRoll(__instance))
                {
                    BattleDiceDeterminismService.ApplyDeterministicCombatRoll(__instance);
                }
            }
        }

        [HarmonyPatch(typeof(SpeedDiceRule), nameof(SpeedDiceRule.Roll))]
        [HarmonyPostfix]
        public static void SpeedDiceRule_Roll_Postfix(BattleUnitModel unitModel, List<SpeedDice> __result)
        {
            BattleDiceDeterminismService.ApplyDeterministicSpeedRoll(unitModel, __result);
        }
    }
}
