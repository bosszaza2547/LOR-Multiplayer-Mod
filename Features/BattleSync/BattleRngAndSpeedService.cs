using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Lobby;
using RuinaSimpleCoop.Network;
using RuinaSimpleCoop.Network.Packets;
using UnityEngine;

namespace RuinaSimpleCoop.Features.BattleSync
{
    /// <summary>
    /// Synchronizes RNG seeds (both UnityEngine.Random and Library of Ruina's RandomUtil.randomValue)
    /// and battle speed (1x / 2x via StageController.SetTimeLevel) from Host to Clients.
    /// </summary>
    public static class BattleRngAndSpeedService
    {
        private static readonly FieldInfo RandomUtilField =
            AccessTools.Field(typeof(RandomUtil), "randomValue");

        private static readonly AccessTools.FieldRef<StageController, int> StageTimeLevelRef =
            AccessTools.FieldRefAccess<StageController, int>("_timeLevel");

        private static readonly Queue<BattleRngSeedSyncPacket> PendingRoundSeeds = new Queue<BattleRngSeedSyncPacket>();
        private static System.Random _gameplayRng;
        private static int _lastSeedNonce = 1;

        public static bool IsApplyingSpeedSync { get; private set; }
        public static int LastAppliedRoundSeed { get; private set; }
        public static int LastAppliedRoundTurn { get; private set; } = -1;
        public static int CurrentHostTimeLevel { get; private set; } = 1;

        public static void Reset(int preserveAfterSessionId = int.MaxValue)
        {
            if (preserveAfterSessionId == int.MaxValue)
            {
                PendingRoundSeeds.Clear();
            }
            else
            {
                var kept = new List<BattleRngSeedSyncPacket>();
                while (PendingRoundSeeds.Count > 0)
                {
                    var item = PendingRoundSeeds.Dequeue();
                    if (item != null && item.BattleSessionId > preserveAfterSessionId)
                    {
                        kept.Add(item);
                    }
                }
                for (int i = 0; i < kept.Count; i++) PendingRoundSeeds.Enqueue(kept[i]);
            }

            _gameplayRng = null;
            LastAppliedRoundSeed = 0;
            LastAppliedRoundTurn = -1;
            CurrentHostTimeLevel = 1;
        }

        public static bool TryGetGameplayRng(out System.Random rng)
        {
            rng = _gameplayRng;
            return rng != null;
        }

        public static int GenerateSeed(int roundTurn, int seedPhase)
        {
            unchecked
            {
                _lastSeedNonce++;
                int ticks = Environment.TickCount;
                int seed = (ticks * 397) ^ (roundTurn * 7919) ^ (seedPhase * 104729) ^ (_lastSeedNonce * 31);
                return seed == 0 ? 1337 : seed;
            }
        }

        public static void ApplySeed(int seed)
        {
            try
            {
                _gameplayRng = new System.Random(seed);
                UnityEngine.Random.InitState(seed);
                if (RandomUtilField != null)
                {
                    RandomUtilField.SetValue(null, new System.Random(seed));
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ApplySeed warning: {ex.Message}");
            }
        }

        public static int HostGenerateAndBroadcastSeed(int seedPhase, int roundTurn)
        {
            int seed = GenerateSeed(roundTurn, seedPhase);
            ApplySeed(seed);
            LastAppliedRoundSeed = seed;
            LastAppliedRoundTurn = roundTurn;

            if (CoopSessionState.Role == CoopRole.Host)
            {
                var pkt = new BattleRngSeedSyncPacket
                {
                    BattleSessionId = StageSync.StageSyncService.CurrentBattleSessionId,
                    SeedPhase = seedPhase,
                    RoundTurn = roundTurn,
                    Seed = seed
                };
                CoopLobbyManager.HostBroadcast(PacketType.BattleRngSeedSync, JsonUtility.ToJson(pkt));
            }

            return seed;
        }

        public static void ClientReceiveSeed(BattleRngSeedSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;

            if (pkt.SeedPhase == BattleSeedPhase.StartBattle)
            {
                ApplySeed(pkt.Seed);
                LastAppliedRoundSeed = pkt.Seed;
                return;
            }

            if (pkt.SeedPhase == BattleSeedPhase.RoundStart)
            {
                PendingRoundSeeds.Enqueue(pkt);
            }
            else if (pkt.SeedPhase == BattleSeedPhase.CombatStart)
            {
                ApplySeed(pkt.Seed);
                LastAppliedRoundSeed = pkt.Seed;
            }
        }

        public static bool ClientTryConsumeRoundSeed(int expectedRoundTurn, out int seed)
        {
            seed = 0;
            while (PendingRoundSeeds.Count > 0)
            {
                var next = PendingRoundSeeds.Peek();
                if (next.RoundTurn < expectedRoundTurn)
                {
                    // Discard stale seed from earlier round
                    PendingRoundSeeds.Dequeue();
                    continue;
                }

                if (next.RoundTurn == expectedRoundTurn)
                {
                    PendingRoundSeeds.Dequeue();
                    seed = next.Seed;
                    ApplySeed(seed);
                    LastAppliedRoundSeed = seed;
                    LastAppliedRoundTurn = expectedRoundTurn;
                    return true;
                }

                // Seed is for a future round; wait
                return false;
            }

            return false;
        }

        public static void HostBroadcastTimeLevel(int timeLevel)
        {
            if (CoopSessionState.Role != CoopRole.Host) return;
            CurrentHostTimeLevel = timeLevel;

            var pkt = new BattleSpeedSyncPacket { TimeLevel = timeLevel };
            CoopLobbyManager.HostBroadcast(PacketType.BattleSpeedSync, JsonUtility.ToJson(pkt));
        }

        public static void ClientHandleTimeLevel(BattleSpeedSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;

            CurrentHostTimeLevel = pkt.TimeLevel;
            var stage = StageController.Instance;
            if (stage == null) return;

            try
            {
                IsApplyingSpeedSync = true;
                stage.SetTimeLevel(pkt.TimeLevel);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ClientHandleTimeLevel warning: {ex.Message}");
            }
            finally
            {
                IsApplyingSpeedSync = false;
            }
        }

        public static int GetCurrentTimeLevel()
        {
            var stage = StageController.Instance;
            if (stage == null || StageTimeLevelRef == null) return CurrentHostTimeLevel;
            return StageTimeLevelRef(stage);
        }
    }
}
