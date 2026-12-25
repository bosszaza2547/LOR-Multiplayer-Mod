using System;
using System.Collections.Generic;
using RuinaSimpleCoop.Config;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.BattleSync;
using RuinaSimpleCoop.Features.Lobby;
using RuinaSimpleCoop.Features.Loadout;
using RuinaSimpleCoop.Network;
using RuinaSimpleCoop.Network.Packets;
using UnityEngine;

namespace RuinaSimpleCoop.Features.EmotionEgo
{
    /// <summary>
    /// Host-authoritative Per-Player Abnormality &amp; E.G.O selection service.
    /// Intercepts vanilla team-floor LevelUpUI and generates 1-of-3 offers per active living player
    /// based on each player's chosen FloorAffinity and Host's floor progression.
    /// Spectators and players with no living units are skipped automatically.
    /// </summary>
    public static class PerPlayerEmotionService
    {
        private const int OfferChoiceCount = 3;

        private static readonly HarmonyLib.AccessTools.FieldRef<BattlePersonalEgoCardDetail, List<BattleDiceCardModel>> PersonalEgoCardsAllRef =
            HarmonyLib.AccessTools.FieldRefAccess<BattlePersonalEgoCardDetail, List<BattleDiceCardModel>>("_cardsAll");
        private static readonly HarmonyLib.AccessTools.FieldRef<BattlePersonalEgoCardDetail, List<BattleDiceCardModel>> PersonalEgoCardInHandRef =
            HarmonyLib.AccessTools.FieldRefAccess<BattlePersonalEgoCardDetail, List<BattleDiceCardModel>>("_cardInHand");

        private static int _nextSessionId = 1;
        private static EmotionOfferBatchPacket _activeOfferBatch;
        private static readonly Queue<EmotionOfferKind> HostPendingQueue = new Queue<EmotionOfferKind>();
        private static readonly Dictionary<string, EmotionChoiceSubmitPacket> HostSubmittedChoices =
            new Dictionary<string, EmotionChoiceSubmitPacket>(StringComparer.Ordinal);
        private static readonly HashSet<string> CompletedPlayerIds =
            new HashSet<string>(StringComparer.Ordinal);

        // Per-battle history so players are not offered duplicates they already picked
        private static readonly Dictionary<string, HashSet<string>> PickedAbnoKeysByPlayer =
            new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        private static readonly Dictionary<string, HashSet<int>> PickedEgoCardIdsByPlayer =
            new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);

        // Client sync tracking
        private static int _clientFinishedRoundTurn = -1;
        private static int _clientWaitingRoundTurn = -1;
        private static int _lastHostFinishedBroadcastRound = -1;
        private static string _statusBannerText = "";

        public static EmotionOfferBatchPacket ActiveOfferBatch => _activeOfferBatch;
        public static string StatusBannerText => _statusBannerText;
        public static bool IsSessionActive => _activeOfferBatch != null;

        public static void Reset()
        {
            _nextSessionId = 1;
            _activeOfferBatch = null;
            HostPendingQueue.Clear();
            HostSubmittedChoices.Clear();
            CompletedPlayerIds.Clear();
            PickedAbnoKeysByPlayer.Clear();
            PickedEgoCardIdsByPlayer.Clear();
            _clientFinishedRoundTurn = -1;
            _clientWaitingRoundTurn = -1;
            _lastHostFinishedBroadcastRound = -1;
            _statusBannerText = "";
            NativeLevelUpUiBridge.CloseNativeUi();
        }

        public static void OnBattleStarted()
        {
            Reset();
            BannedAbnoStore.EnsureLoaded();
        }

        public static bool HasPlayerCompletedCurrentSession(string playerId)
        {
            return !string.IsNullOrEmpty(playerId) && CompletedPlayerIds.Contains(playerId);
        }

        /// <summary>
        /// Returns all pending offers that the local user should pick right now
        /// (their own offer, plus any Host-takeover offers if running as Host).
        /// Returns empty list for Spectators or dead players.
        /// </summary>
        public static List<PlayerEmotionOfferDto> GetPendingLocalOffers()
        {
            var result = new List<PlayerEmotionOfferDto>();
            if (_activeOfferBatch == null || _activeOfferBatch.Offers == null) return result;

            string localId = CoopSessionState.LocalPlayerId;
            bool isHost = CoopSessionState.Role == CoopRole.Host;

            for (int i = 0; i < _activeOfferBatch.Offers.Count; i++)
            {
                var offer = _activeOfferBatch.Offers[i];
                if (offer == null || CompletedPlayerIds.Contains(offer.PlayerId)) continue;

                bool isMine = string.Equals(offer.PlayerId, localId, StringComparison.Ordinal);
                bool isHostTakeover = isHost && offer.IsTakenOverByHost;

                if (isMine || isHostTakeover)
                {
                    result.Add(offer);
                }
            }

            return result;
        }

        // ------------------------------------------------------------------
        // StageController.RoundEndPhase_ChoiceEmotionCard Interception
        // ------------------------------------------------------------------

        /// <summary>
        /// Called from EmotionEgoPatches Prefix on StageController.RoundEndPhase_ChoiceEmotionCard.
        /// Returns true when the round-end emotion phase is finished and vanilla can advance;
        /// returns false to hold the phase while players pick their per-player Abno/E.G.O cards.
        /// </summary>
        public static bool HandleRoundEndChoicePhase(StageController stage)
        {
            if (stage == null) return true;

            // If the battle is already decided (all players dead, or all enemies dead on the final Act/wave),
            // never stall on Abnormality / E.G.O selection — let both Host & Client advance to Victory/Defeat.
            if (IsBattleAlreadyDecided(stage))
            {
                var floor = stage.GetCurrentStageFloorModel();
                if (floor?.team != null)
                {
                    floor.team.skillPoint = 0;
                    floor.team.egoSelectionPoint = 0;
                    if (floor.team.emotionLevel >= floor.team.currentSelectEmotionLevel)
                    {
                        floor.team.currentSelectEmotionLevel = floor.team.emotionLevel + 1;
                    }
                }

                if (CoopSessionState.Role == CoopRole.Host)
                {
                    HostBroadcastRoundFinishedIfNeeded(stage.RoundTurn);
                }

                _activeOfferBatch = null;
                _clientWaitingRoundTurn = -1;
                _statusBannerText = "";
                NativeLevelUpUiBridge.CloseNativeUi();
                return true;
            }

            if (CoopSessionState.Role == CoopRole.Host)
            {
                return HostHandleChoicePhase(stage);
            }
            if (CoopSessionState.Role == CoopRole.Client)
            {
                return ClientHandleChoicePhase(stage);
            }
            return true;
        }

        private static bool IsBattleAlreadyDecided(StageController stage)
        {
            var mgr = BattleObjectManager.instance;
            if (mgr == null) return false;

            var alivePlayers = mgr.GetAliveList(Faction.Player);
            if (alivePlayers == null || alivePlayers.Count == 0) return true;

            var aliveEnemies = mgr.GetAliveList(Faction.Enemy);
            if (aliveEnemies == null || aliveEnemies.Count == 0)
            {
                // Multi-Act stages still have another wave to play; only skip on the final wave.
                var stageModel = stage.GetStageModel();
                var currentWave = stage.GetCurrentWaveModel();
                var waveList = stageModel?.waveList;
                if (waveList == null || waveList.Count <= 1) return true;

                bool hasNextWave = false;
                for (int i = 0; i < waveList.Count; i++)
                {
                    var w = waveList[i];
                    if (w != null && !ReferenceEquals(w, currentWave) && !w.IsUnavailable())
                    {
                        hasNextWave = true;
                        break;
                    }
                }
                if (!hasNextWave) return true;
            }

            return false;
        }

        private static void HostBroadcastRoundFinishedIfNeeded(int roundTurn)
        {
            if (_lastHostFinishedBroadcastRound == roundTurn) return;
            _lastHostFinishedBroadcastRound = roundTurn;

            var emptyFinish = new EmotionApplyBatchPacket
            {
                SessionId = _nextSessionId++,
                RoundTurn = roundTurn,
                SessionFinished = true
            };
            CoopLobbyManager.HostBroadcast(
                PacketType.EmotionApplyBatch,
                PacketSerializer.Serialize(emptyFinish));
        }

        private static bool HostHandleChoicePhase(StageController stage)
        {
            if (_activeOfferBatch != null)
            {
                return false; // Waiting for players to finish picking
            }

            var floor = stage.GetCurrentStageFloorModel();
            if (floor == null || floor.team == null) return true;

            if (HostPendingQueue.Count == 0)
            {
                // Vanilla LoR initializes currentSelectEmotionLevel = 1 and checks:
                // HasSkillPoint() => currentSelectEmotionLevel <= emotionLevel || egoSelectionPoint > 0
                int nextSelectLevel = Math.Max(1, floor.team.currentSelectEmotionLevel);
                int currentEmotionLevel = Math.Max(0, floor.team.emotionLevel);
                int abnoPicks = currentEmotionLevel >= nextSelectLevel
                    ? (currentEmotionLevel - nextSelectLevel + 1)
                    : 0;

                // E.G.O picks: match vanilla LoR rule (EmotionBattleTeamModel.UpdateCoin):
                // Award 1 E.G.O pick when crossing Team Emotion Levels 3, 4, and 5 (for players whose
                // effective FloorAffinity has Realization cleared, i.e. Floor Level >= 6).
                int egoPicks = Math.Max(0, floor.team.egoSelectionPoint);
                if (egoPicks == 0 && abnoPicks > 0)
                {
                    for (int lv = nextSelectLevel; lv <= currentEmotionLevel; lv++)
                    {
                        if (lv >= 3 && lv <= 5)
                        {
                            egoPicks++;
                        }
                    }
                }

                if (abnoPicks == 0 && egoPicks == 0)
                {
                    // Always notify Client that Host is not dealing cards this round so Client
                    // never hangs on "Waiting for Host to deal Abnormality / E.G.O cards..."
                    // if Client's local emotion counter ticked over on this round.
                    HostBroadcastRoundFinishedIfNeeded(stage.RoundTurn);
                    return true;
                }

                // Consume vanilla team-floor counters using vanilla's 1-based next-level convention
                floor.team.skillPoint = 0;
                floor.team.egoSelectionPoint = 0;
                floor.team.currentSelectEmotionLevel = currentEmotionLevel + 1;

                for (int i = 0; i < abnoPicks; i++) HostPendingQueue.Enqueue(EmotionOfferKind.Abnormality);
                for (int i = 0; i < egoPicks; i++) HostPendingQueue.Enqueue(EmotionOfferKind.Ego);
            }

            return !HostTryStartNextQueuedSession(stage);
        }

        private static bool ClientHandleChoicePhase(StageController stage)
        {
            var floor = stage.GetCurrentStageFloorModel();
            bool hadVanillaPoints = false;
            if (floor != null && floor.team != null)
            {
                int nextSelectLevel = Math.Max(1, floor.team.currentSelectEmotionLevel);
                int currentEmotionLevel = Math.Max(0, floor.team.emotionLevel);
                hadVanillaPoints =
                    currentEmotionLevel >= nextSelectLevel ||
                    floor.team.egoSelectionPoint > 0;

                // Always consume vanilla team counters so vanilla LevelUpUI never opens on Client
                floor.team.skillPoint = 0;
                floor.team.egoSelectionPoint = 0;
                if (hadVanillaPoints)
                {
                    floor.team.currentSelectEmotionLevel = currentEmotionLevel + 1;
                }
            }

            int roundTurn = stage.RoundTurn;

            if (_clientFinishedRoundTurn >= roundTurn)
            {
                _clientWaitingRoundTurn = -1;
                _statusBannerText = "";
                return true;
            }

            if (_activeOfferBatch != null)
            {
                _clientWaitingRoundTurn = roundTurn;
                return false;
            }

            if (hadVanillaPoints)
            {
                _clientWaitingRoundTurn = roundTurn;
                _statusBannerText = "Waiting for Host to deal Abnormality / E.G.O cards...";
                return false;
            }

            if (_clientWaitingRoundTurn == roundTurn)
            {
                return false;
            }

            return true;
        }

        // ------------------------------------------------------------------
        // Host: Offer Generation & Completion
        // ------------------------------------------------------------------

        private static bool HostTryStartNextQueuedSession(StageController stage)
        {
            var floor = stage.GetCurrentStageFloorModel();
            int teamEmotionLevel = floor?.team != null ? Math.Max(1, floor.team.emotionLevel) : 1;
            int roundTurn = stage.RoundTurn;

            while (HostPendingQueue.Count > 0)
            {
                var kind = HostPendingQueue.Dequeue();
                var batch = HostBuildOfferBatch(stage, roundTurn, teamEmotionLevel, kind);

                if (batch.Offers.Count > 0)
                {
                    Debug.Log($"[RuinaSimpleCoop] Dealing {kind} offers (Session {batch.SessionId}, Round {roundTurn}, Lv.{teamEmotionLevel}) to {batch.Offers.Count} player(s).");
                    _activeOfferBatch = batch;
                    HostSubmittedChoices.Clear();
                    CompletedPlayerIds.Clear();
                    _statusBannerText = BuildWaitingSummary();

                    CoopLobbyManager.HostBroadcast(
                        PacketType.EmotionOfferBatch,
                        PacketSerializer.Serialize(batch));

                    // Auto-pick for any Dummy clients immediately
                    AutoPickForDummies();
                    HostCheckIfAllChoicesReceived();

                    return _activeOfferBatch != null;
                }
            }

            // All queued picks had 0 eligible offers (e.g. everyone dead or exhausted pool)
            var emptyFinish = new EmotionApplyBatchPacket
            {
                SessionId = _nextSessionId++,
                RoundTurn = roundTurn,
                SessionFinished = true
            };
            CoopLobbyManager.HostBroadcast(
                PacketType.EmotionApplyBatch,
                PacketSerializer.Serialize(emptyFinish));
            _statusBannerText = "";
            return false;
        }

        private static EmotionOfferBatchPacket HostBuildOfferBatch(
            StageController stage,
            int roundTurn,
            int teamEmotionLevel,
            EmotionOfferKind kind)
        {
            var batch = new EmotionOfferBatchPacket
            {
                SessionId = _nextSessionId++,
                RoundTurn = roundTurn,
                TeamEmotionLevel = teamEmotionLevel,
                Kind = kind
            };

            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                var player = CoopSessionState.Players[i];
                if (player == null) continue;

                // Skip spectators / mid-battle reconnectors
                if (player.IsWaitingForBattleEnd) continue;
                if (CoopSessionState.IsSpectatorMode && !player.IsHost) continue;

                // Skip dead players (no alive units owned by this player)
                var aliveUnits = GetAliveUnitsForPlayer(player.PlayerId);
                if (aliveUnits.Count == 0) continue;

                SephirahType resolvedFloor = ResolveEffectiveFloor(player, stage.CurrentFloor);
                var options = kind == EmotionOfferKind.Abnormality
                    ? GenerateAbnoOptions(player.PlayerId, resolvedFloor, teamEmotionLevel)
                    : GenerateEgoOptions(player.PlayerId, resolvedFloor);

                if (options.Count == 0) continue;

                var offer = new PlayerEmotionOfferDto
                {
                    PlayerId = player.PlayerId,
                    PlayerName = player.PlayerName,
                    IsTakenOverByHost = !player.IsHost && (player.IsTakenOverByHost || !player.IsConnected),
                    FloorAffinity = (int)resolvedFloor,
                    Options = options
                };

                for (int u = 0; u < aliveUnits.Count; u++)
                {
                    offer.AliveUnitIndices.Add(aliveUnits[u].index);
                    offer.AliveUnitNames.Add(aliveUnits[u].UnitData?.unitData?.name ?? $"Unit #{aliveUnits[u].index}");
                }

                batch.Offers.Add(offer);
            }

            return batch;
        }

        private static List<EmotionOptionDto> GenerateAbnoOptions(
            string playerId,
            SephirahType sephirah,
            int teamEmotionLevel)
        {
            var result = new List<EmotionOptionDto>();
            var xmlList = EmotionCardXmlList.Instance;
            if (xmlList == null) return result;

            int floorLevel = GetHostFloorLevel(sephirah);
            int targetGrade = Math.Max(1, Math.Min(3, (teamEmotionLevel + 1) / 2));

            var pickedSet = GetOrCreateAbnoSet(playerId);
            var candidates = new List<EmotionCardXmlInfo>();
            var seenKeys = new HashSet<string>(StringComparer.Ordinal);

            // Primary pool: matching Abno Tier (1 for Team Lv 1-2, 2 for Lv 3-4, 3 for Lv 5);
            // fallback to lower tiers if < 3 unpicked cards remain.
            for (int g = targetGrade; g >= 1 && candidates.Count < OfferChoiceCount; g--)
            {
                var list = xmlList.GetDataList(sephirah, floorLevel, g);
                if (list == null) continue;

                for (int i = 0; i < list.Count; i++)
                {
                    var card = list[i];
                    if (card == null) continue;
                    string key = MakeAbnoKey(card.Sephirah, card.id);
                    if (pickedSet.Contains(key) || seenKeys.Contains(key)) continue;
                    if (BannedAbnoStore.IsBanned(card)) continue;
                    if (!EmotionCardXmlList.IsEmotionCardEnable(card)) continue;

                    seenKeys.Add(key);
                    candidates.Add(card);
                }
            }

            // Secondary fallback by grade if GetDataList(sephirah, floorLevel, lv) returned few cards
            if (candidates.Count < OfferChoiceCount)
            {
                for (int g = targetGrade; g >= 1 && candidates.Count < OfferChoiceCount; g--)
                {
                    var byLevel = xmlList.GetDataListByLevel(sephirah, g);
                    if (byLevel == null) continue;

                    for (int i = 0; i < byLevel.Count; i++)
                    {
                        var card = byLevel[i];
                        if (card == null) continue;
                        string key = MakeAbnoKey(card.Sephirah, card.id);
                        if (pickedSet.Contains(key) || seenKeys.Contains(key)) continue;
                        if (BannedAbnoStore.IsBanned(card)) continue;
                        if (!EmotionCardXmlList.IsEmotionCardEnable(card)) continue;

                        seenKeys.Add(key);
                        candidates.Add(card);
                    }
                }
            }

            Shuffle(candidates);
            int take = Math.Min(OfferChoiceCount, candidates.Count);
            for (int i = 0; i < take; i++)
            {
                result.Add(BuildAbnoOptionDto(candidates[i]));
            }

            return result;
        }

        private static List<EmotionOptionDto> GenerateEgoOptions(string playerId, SephirahType sephirah)
        {
            var result = new List<EmotionOptionDto>();
            var egoList = EmotionEgoXmlList.Instance;
            if (egoList == null) return result;

            int floorLevel = GetHostFloorLevel(sephirah);
            // In vanilla LoR (EmotionBattleTeamModel.UpdateCoin & CanUsingEgo),
            // floor E.G.O pages ONLY unlock at Floor Level >= 6 (after clearing Floor Realization).
            if (floorLevel < 6) return result;

            var rawList = egoList.GetDataList(sephirah);
            if (rawList == null || rawList.Count == 0) return result;

            var pickedSet = GetOrCreateEgoSet(playerId);
            var candidates = new List<EmotionEgoXmlInfo>();
            var seenIds = new HashSet<int>();

            for (int i = 0; i < rawList.Count; i++)
            {
                var ego = rawList[i];
                if (ego == null || ego.CardId == null) continue;
                int cardId = ego.CardId.id;
                if (pickedSet.Contains(cardId) || seenIds.Contains(cardId)) continue;

                seenIds.Add(cardId);
                candidates.Add(ego);
            }

            Shuffle(candidates);
            int take = Math.Min(OfferChoiceCount, candidates.Count);
            for (int i = 0; i < take; i++)
            {
                result.Add(BuildEgoOptionDto(candidates[i]));
            }

            return result;
        }

        // ------------------------------------------------------------------
        // Choice Submission (Local & Network)
        // ------------------------------------------------------------------

        public static void SubmitLocalChoice(string playerId, int optionIndex, int targetUnitIndex)
        {
            if (_activeOfferBatch == null || string.IsNullOrEmpty(playerId)) return;

            var pkt = new EmotionChoiceSubmitPacket
            {
                SessionId = _activeOfferBatch.SessionId,
                PlayerId = playerId,
                OptionIndex = optionIndex,
                TargetUnitIndex = targetUnitIndex
            };

            if (CoopSessionState.Role == CoopRole.Host)
            {
                HostRecordChoice(pkt);
            }
            else if (CoopSessionState.Role == CoopRole.Client)
            {
                CompletedPlayerIds.Add(playerId);
                _statusBannerText = "Choice submitted! Waiting for other players...";
                CoopLobbyManager.ClientSend(PacketType.EmotionChoiceSubmit, JsonUtility.ToJson(pkt));
            }
        }

        public static void HostHandleChoiceSubmit(LobbyPlayerState sender, EmotionChoiceSubmitPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Host || sender == null || pkt == null) return;
            if (_activeOfferBatch == null || pkt.SessionId != _activeOfferBatch.SessionId) return;

            // Enforce that a client can only submit for themselves
            pkt.PlayerId = sender.PlayerId;
            HostRecordChoice(pkt);
        }

        public static void HostForceAutoPickRemaining()
        {
            if (CoopSessionState.Role != CoopRole.Host || _activeOfferBatch == null) return;

            int sessionId = _activeOfferBatch.SessionId;
            var offersSnapshot = new List<PlayerEmotionOfferDto>(_activeOfferBatch.Offers);
            for (int i = 0; i < offersSnapshot.Count; i++)
            {
                if (_activeOfferBatch == null || _activeOfferBatch.SessionId != sessionId) break;
                var offer = offersSnapshot[i];
                if (offer == null || HostSubmittedChoices.ContainsKey(offer.PlayerId)) continue;
                int defaultTarget = offer.AliveUnitIndices.Count > 0 ? offer.AliveUnitIndices[0] : -1;
                HostRecordChoice(new EmotionChoiceSubmitPacket
                {
                    SessionId = sessionId,
                    PlayerId = offer.PlayerId,
                    OptionIndex = 0,
                    TargetUnitIndex = defaultTarget
                });
            }
        }

        /// <summary>
        /// If a player disconnects mid-selection, transfer their pending offer to Host immediately
        /// so the round never deadlocks.
        /// </summary>
        public static void HostHandlePlayerDisconnected(string playerId)
        {
            if (CoopSessionState.Role != CoopRole.Host || _activeOfferBatch == null) return;
            if (string.IsNullOrEmpty(playerId) || HostSubmittedChoices.ContainsKey(playerId)) return;

            for (int i = 0; i < _activeOfferBatch.Offers.Count; i++)
            {
                if (string.Equals(_activeOfferBatch.Offers[i].PlayerId, playerId, StringComparison.Ordinal))
                {
                    _activeOfferBatch.Offers[i].IsTakenOverByHost = true;
                    _statusBannerText = BuildWaitingSummary();
                    break;
                }
            }
        }

        private static void AutoPickForDummies()
        {
            if (_activeOfferBatch == null) return;
            for (int i = 0; i < _activeOfferBatch.Offers.Count; i++)
            {
                var offer = _activeOfferBatch.Offers[i];
                var p = FindLobbyPlayer(offer.PlayerId);
                if (p != null && p.IsDummy)
                {
                    int defaultTarget = offer.AliveUnitIndices.Count > 0 ? offer.AliveUnitIndices[0] : -1;
                    HostSubmittedChoices[offer.PlayerId] = new EmotionChoiceSubmitPacket
                    {
                        SessionId = _activeOfferBatch.SessionId,
                        PlayerId = offer.PlayerId,
                        OptionIndex = 0,
                        TargetUnitIndex = defaultTarget
                    };
                    CompletedPlayerIds.Add(offer.PlayerId);
                }
            }
        }

        private static void HostRecordChoice(EmotionChoiceSubmitPacket pkt)
        {
            if (_activeOfferBatch == null || pkt == null) return;
            if (pkt.SessionId != _activeOfferBatch.SessionId) return;

            var offer = FindOffer(_activeOfferBatch, pkt.PlayerId);
            if (offer == null || offer.Options.Count == 0) return;

            pkt.OptionIndex = Math.Max(0, Math.Min(offer.Options.Count - 1, pkt.OptionIndex));
            if (!offer.AliveUnitIndices.Contains(pkt.TargetUnitIndex))
            {
                pkt.TargetUnitIndex = offer.AliveUnitIndices.Count > 0 ? offer.AliveUnitIndices[0] : -1;
            }

            HostSubmittedChoices[pkt.PlayerId] = pkt;
            CompletedPlayerIds.Add(pkt.PlayerId);
            _statusBannerText = BuildWaitingSummary();

            var statusPkt = new EmotionStatusUpdatePacket
            {
                SessionId = _activeOfferBatch.SessionId,
                CompletedPlayerIds = new List<string>(CompletedPlayerIds),
                StatusText = _statusBannerText
            };
            CoopLobbyManager.HostBroadcast(PacketType.EmotionStatusUpdate, PacketSerializer.Serialize(statusPkt));

            HostCheckIfAllChoicesReceived();
        }

        private static void HostCheckIfAllChoicesReceived()
        {
            if (_activeOfferBatch == null) return;
            for (int i = 0; i < _activeOfferBatch.Offers.Count; i++)
            {
                if (!HostSubmittedChoices.ContainsKey(_activeOfferBatch.Offers[i].PlayerId))
                {
                    return;
                }
            }

            // All active players have picked! Build authoritative apply batch
            var applyBatch = new EmotionApplyBatchPacket
            {
                SessionId = _activeOfferBatch.SessionId,
                RoundTurn = _activeOfferBatch.RoundTurn,
                SessionFinished = HostPendingQueue.Count == 0
            };

            for (int i = 0; i < _activeOfferBatch.Offers.Count; i++)
            {
                var offer = _activeOfferBatch.Offers[i];
                var choice = HostSubmittedChoices[offer.PlayerId];
                var opt = offer.Options[choice.OptionIndex];

                if (_activeOfferBatch.Kind == EmotionOfferKind.Abnormality)
                {
                    GetOrCreateAbnoSet(offer.PlayerId).Add(MakeAbnoKey((SephirahType)opt.Sephirah, opt.CardId));
                }
                else
                {
                    GetOrCreateEgoSet(offer.PlayerId).Add(opt.CardId);
                }

                applyBatch.Choices.Add(new AppliedEmotionChoiceDto
                {
                    PlayerId = offer.PlayerId,
                    PlayerName = offer.PlayerName,
                    Kind = _activeOfferBatch.Kind,
                    Sephirah = opt.Sephirah,
                    CardId = opt.CardId,
                    TargetUnitIndex = choice.TargetUnitIndex,
                    AllOwnedAliveUnitIndices = new List<int>(offer.AliveUnitIndices)
                });
            }

            _activeOfferBatch = null;
            HostSubmittedChoices.Clear();
            CompletedPlayerIds.Clear();

            CoopLobbyManager.HostBroadcast(PacketType.EmotionApplyBatch, PacketSerializer.Serialize(applyBatch));
            ApplyBatchLocally(applyBatch);

            if (!applyBatch.SessionFinished && StageController.Instance != null)
            {
                HostTryStartNextQueuedSession(StageController.Instance);
            }
            else
            {
                _statusBannerText = "";
            }
        }

        // ------------------------------------------------------------------
        // Client Packet Handlers
        // ------------------------------------------------------------------

        public static void ClientHandleOfferBatch(EmotionOfferBatchPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;
            _activeOfferBatch = pkt;
            _clientWaitingRoundTurn = pkt.RoundTurn;
            CompletedPlayerIds.Clear();
            _statusBannerText = BuildWaitingSummary();
        }

        public static void ClientHandleStatusUpdate(EmotionStatusUpdatePacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;
            if (_activeOfferBatch == null || pkt.SessionId != _activeOfferBatch.SessionId) return;

            CompletedPlayerIds.Clear();
            if (pkt.CompletedPlayerIds != null)
            {
                for (int i = 0; i < pkt.CompletedPlayerIds.Count; i++)
                {
                    CompletedPlayerIds.Add(pkt.CompletedPlayerIds[i]);
                }
            }
            if (!string.IsNullOrEmpty(pkt.StatusText))
            {
                _statusBannerText = pkt.StatusText;
            }
        }

        public static void ClientHandleApplyBatch(EmotionApplyBatchPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;

            _activeOfferBatch = null;
            CompletedPlayerIds.Clear();
            ApplyBatchLocally(pkt);

            if (pkt.SessionFinished)
            {
                _clientFinishedRoundTurn = Math.Max(_clientFinishedRoundTurn, pkt.RoundTurn);
                _clientWaitingRoundTurn = -1;
                _statusBannerText = "";
            }
            else
            {
                _statusBannerText = "Preparing next selection (E.G.O)...";
            }
        }

        /// <summary>
        /// Safety net: if Host has already moved to a newer round (sent RoundStart RNG seed),
        /// never leave Client deadlocked waiting for an emotion deal on an earlier round.
        /// </summary>
        public static void ClientNotifyHostAdvancedToRound(int hostRoundTurn)
        {
            if (CoopSessionState.Role != CoopRole.Client) return;
            if (_activeOfferBatch != null) return;
            if (hostRoundTurn > 0 && hostRoundTurn - 1 > _clientFinishedRoundTurn)
            {
                _clientFinishedRoundTurn = hostRoundTurn - 1;
                if (_clientWaitingRoundTurn <= _clientFinishedRoundTurn)
                {
                    _clientWaitingRoundTurn = -1;
                    _statusBannerText = "";
                }
            }
        }

        // ------------------------------------------------------------------
        // Authoritative Application (Both Host & Client)
        // ------------------------------------------------------------------

        private static void ApplyBatchLocally(EmotionApplyBatchPacket pkt)
        {
            if (pkt == null || pkt.Choices == null) return;

            for (int i = 0; i < pkt.Choices.Count; i++)
            {
                var choice = pkt.Choices[i];
                if (choice == null) continue;

                try
                {
                    if (choice.Kind == EmotionOfferKind.Abnormality)
                    {
                        ApplyAbnormalityChoice(choice);
                    }
                    else
                    {
                        ApplyEgoChoice(choice);
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[RuinaSimpleCoop] Failed to apply {choice.Kind} choice for {choice.PlayerName}: {ex.Message}");
                }
            }
        }

        private static void ApplyAbnormalityChoice(AppliedEmotionChoiceDto choice)
        {
            var info = EmotionCardXmlList.Instance?.GetData(choice.CardId, (SephirahType)choice.Sephirah);
            if (info == null) return;

            if (info.TargetType == EmotionTargetType.All || info.TargetType == EmotionTargetType.AllIncludingEnemy)
            {
                // Apply to ALL alive allies on the team (true AoE / team-wide Abnormality page)
                var allAliveAllies = BattleObjectManager.instance?.GetAliveList(Faction.Player);
                if (allAliveAllies != null)
                {
                    for (int i = 0; i < allAliveAllies.Count; i++)
                    {
                        var unit = allAliveAllies[i];
                        if (unit != null && !unit.IsDead())
                        {
                            unit.emotionDetail?.ApplyEmotionCard(info, true);
                        }
                    }
                }

                if (info.TargetType == EmotionTargetType.AllIncludingEnemy)
                {
                    StageController.Instance?.GetCurrentWaveModel()?.ApplyEmotionCard(info);
                }
            }
            else
            {
                var target = FindPlayerBattleUnit(choice.TargetUnitIndex);
                if ((target == null || target.IsDead()) && choice.AllOwnedAliveUnitIndices.Count > 0)
                {
                    target = FindPlayerBattleUnit(choice.AllOwnedAliveUnitIndices[0]);
                }
                if (target != null && !target.IsDead())
                {
                    target.emotionDetail?.ApplyEmotionCard(info, true);
                }
            }
        }

        private static void ApplyEgoChoice(AppliedEmotionChoiceDto choice)
        {
            var egoList = EmotionEgoXmlList.Instance;
            if (egoList == null) return;

            var ego = egoList.GetData(choice.CardId, (SephirahType)choice.Sephirah)
                      ?? egoList.GetData(choice.CardId);
            if (ego == null || ego.CardId == null) return;

            var target = FindPlayerBattleUnit(choice.TargetUnitIndex);
            if ((target == null || target.IsDead()) && choice.AllOwnedAliveUnitIndices.Count > 0)
            {
                target = FindPlayerBattleUnit(choice.AllOwnedAliveUnitIndices[0]);
            }

            if (target != null && !target.IsDead() && target.personalEgoDetail != null)
            {
                if (!target.personalEgoDetail.ExistsCard(ego.CardId.id))
                {
                    // Note: vanilla BattlePersonalEgoCardDetail.AddCard rejects Floor E.G.O cards because
                    // it checks `if (!cardItem.IsPersonal()) return;`. Floor E.G.O cards have IsFloorEgo()==true
                    // and IsPersonal()==false, so we construct & insert them directly into _cardsAll / _cardInHand
                    // so the red E.G.O toggle button activates and BattlePersonalEgoCardDetail.AddEgoCoolTime works!
                    var cardItem = ItemXmlDataList.instance?.GetCardItem(ego.CardId, false);
                    if (cardItem != null)
                    {
                        if (cardItem.IsPersonal())
                        {
                            target.personalEgoDetail.AddCard(ego.CardId);
                        }
                        else if (PersonalEgoCardsAllRef != null && PersonalEgoCardInHandRef != null)
                        {
                            var card = BattleDiceCardModel.CreatePlayingCard(cardItem);
                            if (card != null)
                            {
                                card.owner = target;
                                try
                                {
                                    string skin = card.GetSkin();
                                    if (!string.IsNullOrEmpty(skin)) Util.PreLoadPrefab("EGOs/[Prefab]" + skin);
                                    string map = card.GetMap();
                                    if (!string.IsNullOrEmpty(map)) Util.PreLoadPrefab("CreatureMaps/CreatureMap_" + map);
                                }
                                catch { }

                                var cardsAll = PersonalEgoCardsAllRef(target.personalEgoDetail);
                                var cardInHand = PersonalEgoCardInHandRef(target.personalEgoDetail);
                                cardsAll?.Add(card);
                                cardInHand?.Add(card);

                                if (card.XmlData != null && card.XmlData.IsEgo())
                                {
                                    card.ResetCoolTime();
                                    card.SetMaxCooltime();
                                    card.SetCurrentCostMax();
                                }
                            }
                        }
                    }
                }
            }
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private static SephirahType ResolveEffectiveFloor(LobbyPlayerState player, SephirahType stageFloor)
        {
            if (player != null &&
                player.FloorAffinity != SephirahType.None &&
                LibraryModel.Instance != null &&
                LibraryModel.Instance.IsOpenedSephirah(player.FloorAffinity))
            {
                return player.FloorAffinity;
            }
            return stageFloor != SephirahType.None ? stageFloor : SephirahType.Keter;
        }

        public static int GetMaxAffinityEmotionLevelCap(SephirahType stageFloor)
        {
            int maxCap = GetHostFloorLevel(stageFloor);
            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                var p = CoopSessionState.Players[i];
                if (p == null || p.IsWaitingForBattleEnd) continue;
                var sep = ResolveEffectiveFloor(p, stageFloor);
                int lv = GetHostFloorLevel(sep);
                if (lv > maxCap) maxCap = lv;
            }
            return Math.Max(1, Math.Min(5, maxCap));
        }

        private static int GetHostFloorLevel(SephirahType sephirah)
        {
            var floor = LibraryModel.Instance?.GetFloor(sephirah);
            if (floor == null) return 1;
            return Math.Max(1, floor.Level);
        }

        private static List<BattleUnitModel> GetAliveUnitsForPlayer(string playerId)
        {
            var list = new List<BattleUnitModel>();
            var manager = BattleObjectManager.instance;
            if (manager == null) return list;

            var alive = manager.GetAliveList(Faction.Player);
            if (alive == null) return list;

            for (int i = 0; i < alive.Count; i++)
            {
                var unit = alive[i];
                if (unit == null || unit.IsDead()) continue;

                int slotIdx = BattleCardSyncService.ResolveBattleUnitSlotIndex(unit);
                var slot = UnitOwnershipService.GetSlotByIndex(slotIdx);
                if (slot != null && string.Equals(slot.OwnerPlayerId, playerId, StringComparison.Ordinal))
                {
                    list.Add(unit);
                }
            }

            return list;
        }

        private static BattleUnitModel FindPlayerBattleUnit(int unitIndex)
        {
            if (unitIndex < 0) return null;
            var manager = BattleObjectManager.instance;
            if (manager == null) return null;
            var list = manager.GetList(Faction.Player);
            if (list == null) return null;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && list[i].index == unitIndex)
                {
                    return list[i];
                }
            }
            return null;
        }

        private static EmotionOptionDto BuildAbnoOptionDto(EmotionCardXmlInfo card)
        {
            string title = card.Name;
            string desc = "";

            try
            {
                var localized = AbnormalityCardDescXmlList.Instance?.GetAbnormalityCard(card.Name);
                if (localized != null)
                {
                    if (!string.IsNullOrEmpty(localized.cardName)) title = localized.cardName;
                    if (!string.IsNullOrEmpty(localized.abilityDesc)) desc = localized.abilityDesc;
                }
            }
            catch
            {
                // Fallback to internal name
            }

            return new EmotionOptionDto
            {
                CardId = card.id,
                Sephirah = (int)card.Sephirah,
                InternalName = card.Name ?? "",
                Title = title,
                Description = desc,
                EmotionLevel = card.EmotionLevel,
                MentalState = (int)card.State,
                TargetType = (int)card.TargetType
            };
        }

        private static EmotionOptionDto BuildEgoOptionDto(EmotionEgoXmlInfo ego)
        {
            string title = $"E.G.O #{ego.CardId.id}";
            string desc = "";

            try
            {
                string cardName = BattleCardDescXmlList.Instance?.GetCardName(ego.CardId);
                if (!string.IsNullOrEmpty(cardName)) title = cardName;
                else
                {
                    var item = ItemXmlDataList.instance?.GetCardItem(ego.CardId, false);
                    if (item != null && !string.IsNullOrEmpty(item.Name)) title = item.Name;
                }

                string abilityDesc = BattleCardDescXmlList.Instance?.GetAbilityDesc(ego.CardId);
                if (!string.IsNullOrEmpty(abilityDesc)) desc = abilityDesc;
            }
            catch
            {
                // Fallback to card ID
            }

            return new EmotionOptionDto
            {
                CardId = ego.CardId.id,
                Sephirah = (int)ego.Sephirah,
                InternalName = "",
                Title = title,
                Description = desc,
                EmotionLevel = 0,
                MentalState = 0,
                TargetType = (int)EmotionTargetType.SelectOne
            };
        }

        private static PlayerEmotionOfferDto FindOffer(EmotionOfferBatchPacket batch, string playerId)
        {
            if (batch == null || batch.Offers == null) return null;
            for (int i = 0; i < batch.Offers.Count; i++)
            {
                if (string.Equals(batch.Offers[i].PlayerId, playerId, StringComparison.Ordinal))
                {
                    return batch.Offers[i];
                }
            }
            return null;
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

        private static HashSet<string> GetOrCreateAbnoSet(string playerId)
        {
            if (!PickedAbnoKeysByPlayer.TryGetValue(playerId, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                PickedAbnoKeysByPlayer[playerId] = set;
            }
            return set;
        }

        private static HashSet<int> GetOrCreateEgoSet(string playerId)
        {
            if (!PickedEgoCardIdsByPlayer.TryGetValue(playerId, out var set))
            {
                set = new HashSet<int>();
                PickedEgoCardIdsByPlayer[playerId] = set;
            }
            return set;
        }

        private static string MakeAbnoKey(SephirahType sephirah, int id) => $"{sephirah}:{id}";

        private static string BuildWaitingSummary()
        {
            if (_activeOfferBatch == null || _activeOfferBatch.Offers.Count == 0) return "";
            int done = CompletedPlayerIds.Count;
            int total = _activeOfferBatch.Offers.Count;
            string kindLabel = _activeOfferBatch.Kind == EmotionOfferKind.Ego ? "E.G.O Page" : "Abnormality Page";
            return $"Picking {kindLabel} ({done}/{total} ready)";
        }

        private static void Shuffle<T>(List<T> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                T tmp = list[i];
                list[i] = list[j];
                list[j] = tmp;
            }
        }
    }
}
