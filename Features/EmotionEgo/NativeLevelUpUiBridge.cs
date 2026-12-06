using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Network.Packets;
using RuinaSimpleCoop.UI;
using UnityEngine;

namespace RuinaSimpleCoop.Features.EmotionEgo
{
    /// <summary>
    /// Bridges PerPlayerEmotionService with Library of Ruina's native LevelUpUI
    /// so players pick their 1-of-3 Abnormality &amp; E.G.O cards using the game's original artwork &amp; UI.
    /// </summary>
    public static class NativeLevelUpUiBridge
    {
        private static readonly FieldInfo LoopSoundField =
            AccessTools.Field(typeof(LevelUpUI), "_loopSound");
        private static readonly FieldInfo SelectedCardField =
            AccessTools.Field(typeof(LevelUpUI), "selectedCard");
        private static readonly FieldInfo NeedUnitSelectionField =
            AccessTools.Field(typeof(LevelUpUI), "_needUnitSelection");

        private static int _shownSessionId = -1;
        private static string _shownPlayerId = "";
        private static PlayerEmotionOfferDto _shownOffer;
        private static bool _isDrivingNativeUi;

        // Pending target selection when player owns >1 alive unit (Main + Assistant)
        private static PlayerEmotionOfferDto _pendingTargetOffer;
        private static int _pendingTargetOptionIdx = -1;
        private static string _pendingTargetCardTitle = "";

        public static bool IsDrivingNativeUi => _isDrivingNativeUi;
        public static bool IsAwaitingTargetSelection => _pendingTargetOffer != null;
        public static PlayerEmotionOfferDto PendingTargetOffer => _pendingTargetOffer;
        public static string PendingTargetCardTitle => _pendingTargetCardTitle;
        public static PlayerEmotionOfferDto CurrentShownOffer => _shownOffer;

        public static void Tick()
        {
            if (CoopSessionState.Role == CoopRole.Offline)
            {
                if (_isDrivingNativeUi || _pendingTargetOffer != null) CloseNativeUi();
                return;
            }

            var batch = PerPlayerEmotionService.ActiveOfferBatch;
            var pending = PerPlayerEmotionService.GetPendingLocalOffers();

            if (batch == null || pending.Count == 0)
            {
                if (_isDrivingNativeUi || _pendingTargetOffer != null)
                {
                    CloseNativeUi();
                }
                return;
            }

            // While player is choosing Main vs Assistant target for their clicked card, don't reopen LevelUpUI
            if (_pendingTargetOffer != null)
            {
                return;
            }

            var offer = pending[0];
            if (_isDrivingNativeUi &&
                _shownSessionId == batch.SessionId &&
                string.Equals(_shownPlayerId, offer.PlayerId, StringComparison.Ordinal))
            {
                return; // Already showing this offer in LevelUpUI
            }

            TryOpenNativeUi(batch, offer);
        }

        public static void CloseNativeUi()
        {
            _isDrivingNativeUi = false;
            _shownSessionId = -1;
            _shownPlayerId = "";
            _shownOffer = null;
            _pendingTargetOffer = null;
            _pendingTargetOptionIdx = -1;
            _pendingTargetCardTitle = "";

            try
            {
                var ui = BattleManagerUI.Instance?.ui_levelup;
                if (ui == null) return;

                ReleaseLoopSoundAndRestoreBgm(ui);
                if (NeedUnitSelectionField != null) NeedUnitSelectionField.SetValue(ui, false);
                if (SelectedCardField != null) SelectedCardField.SetValue(ui, false);
                ui.SetRootCanvas(false);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] CloseNativeUi warning: {ex.Message}");
            }
        }

        public static void ConfirmTargetSelection(int targetUnitIndex)
        {
            if (_pendingTargetOffer == null) return;
            string playerId = _pendingTargetOffer.PlayerId;
            int optionIdx = _pendingTargetOptionIdx;

            _pendingTargetOffer = null;
            _pendingTargetOptionIdx = -1;
            _pendingTargetCardTitle = "";

            PerPlayerEmotionService.SubmitLocalChoice(playerId, optionIdx, targetUnitIndex);
        }

        public static void CancelTargetSelection()
        {
            _pendingTargetOffer = null;
            _pendingTargetOptionIdx = -1;
            _pendingTargetCardTitle = "";
            // Next Tick() will cleanly reopen LevelUpUI for the same offer
        }

        private static void TryOpenNativeUi(EmotionOfferBatchPacket batch, PlayerEmotionOfferDto offer)
        {
            var ui = BattleManagerUI.Instance?.ui_levelup;
            if (ui == null || offer == null || offer.Options == null || offer.Options.Count == 0)
            {
                _isDrivingNativeUi = false;
                return;
            }

            try
            {
                int selectedCount = Math.Max(0, batch.TeamEmotionLevel - 1);

                if (batch.Kind == EmotionOfferKind.Abnormality)
                {
                    var cardList = new List<EmotionCardXmlInfo>();
                    for (int i = 0; i < offer.Options.Count; i++)
                    {
                        var opt = offer.Options[i];
                        var info = EmotionCardXmlList.Instance?.GetData(opt.CardId, (SephirahType)opt.Sephirah);
                        if (info != null) cardList.Add(info);
                    }

                    if (cardList.Count == 0)
                    {
                        _isDrivingNativeUi = false;
                        return;
                    }

                    ui.SetRootCanvas(true);
                    ui.Init(selectedCount, cardList);
                }
                else
                {
                    var egoList = new List<EmotionEgoXmlInfo>();
                    for (int i = 0; i < offer.Options.Count; i++)
                    {
                        var opt = offer.Options[i];
                        var ego = EmotionEgoXmlList.Instance?.GetData(opt.CardId, (SephirahType)opt.Sephirah)
                                  ?? EmotionEgoXmlList.Instance?.GetData(opt.CardId);
                        if (ego != null) egoList.Add(ego);
                    }

                    if (egoList.Count == 0)
                    {
                        _isDrivingNativeUi = false;
                        return;
                    }

                    ui.SetRootCanvas(true);
                    ui.InitEgo(selectedCount, egoList);
                }

                _shownSessionId = batch.SessionId;
                _shownPlayerId = offer.PlayerId;
                _shownOffer = offer;
                _isDrivingNativeUi = true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Failed to open native LevelUpUI (falling back to overlay): {ex.Message}");
                _isDrivingNativeUi = false;
            }
        }

        public static bool HandleNativePassiveSelected(LevelUpUI ui, EmotionPassiveCardUI picked)
        {
            if (!_isDrivingNativeUi || _shownOffer == null) return false;
            if (picked == null || picked.Card == null) return true;

            var card = picked.Card;
            var offer = _shownOffer;
            int optionIdx = FindAbnoOptionIndex(offer, card.Sephirah, card.id);
            if (optionIdx < 0) optionIdx = 0;

            bool needsUnitPick = card.TargetType == EmotionTargetType.SelectOne &&
                                 offer.AliveUnitIndices != null &&
                                 offer.AliveUnitIndices.Count > 1;

            if (needsUnitPick)
            {
                string title = optionIdx < offer.Options.Count ? offer.Options[optionIdx].Title : card.Name;
                CloseNativeUi();
                _pendingTargetOffer = offer;
                _pendingTargetOptionIdx = optionIdx;
                _pendingTargetCardTitle = title;
                return true;
            }

            int targetUnitIdx = CoopEmotionPickerOverlay.ResolveSelectedTarget(offer);
            string playerId = offer.PlayerId;

            CloseNativeUi();
            PerPlayerEmotionService.SubmitLocalChoice(playerId, optionIdx, targetUnitIdx);
            return true;
        }

        public static bool HandleNativeEgoCardSelected(LevelUpUI ui, BattleDiceCardUI picked)
        {
            if (!_isDrivingNativeUi || _shownOffer == null) return false;
            if (picked == null || picked.EgoXmlData == null || picked.EgoXmlData.CardId == null) return true;

            var ego = picked.EgoXmlData;
            var offer = _shownOffer;
            int optionIdx = FindEgoOptionIndex(offer, ego.CardId.id);
            if (optionIdx < 0) optionIdx = 0;

            if (offer.AliveUnitIndices != null && offer.AliveUnitIndices.Count > 1)
            {
                string title = optionIdx < offer.Options.Count ? offer.Options[optionIdx].Title : $"E.G.O #{ego.CardId.id}";
                CloseNativeUi();
                _pendingTargetOffer = offer;
                _pendingTargetOptionIdx = optionIdx;
                _pendingTargetCardTitle = title;
                return true;
            }

            int targetUnitIdx = CoopEmotionPickerOverlay.ResolveSelectedTarget(offer);
            string playerId = offer.PlayerId;

            CloseNativeUi();
            PerPlayerEmotionService.SubmitLocalChoice(playerId, optionIdx, targetUnitIdx);
            return true;
        }

        public static bool HandleNativeEgoSelected(LevelUpUI ui, EmotionEgoCardUI picked)
        {
            if (!_isDrivingNativeUi || _shownOffer == null) return false;
            if (picked == null || picked.Card == null || picked.Card.CardId == null) return true;

            var ego = picked.Card;
            var offer = _shownOffer;
            int optionIdx = FindEgoOptionIndex(offer, ego.CardId.id);
            if (optionIdx < 0) optionIdx = 0;

            if (offer.AliveUnitIndices != null && offer.AliveUnitIndices.Count > 1)
            {
                string title = optionIdx < offer.Options.Count ? offer.Options[optionIdx].Title : $"E.G.O #{ego.CardId.id}";
                CloseNativeUi();
                _pendingTargetOffer = offer;
                _pendingTargetOptionIdx = optionIdx;
                _pendingTargetCardTitle = title;
                return true;
            }

            int targetUnitIdx = CoopEmotionPickerOverlay.ResolveSelectedTarget(offer);
            string playerId = offer.PlayerId;

            CloseNativeUi();
            PerPlayerEmotionService.SubmitLocalChoice(playerId, optionIdx, targetUnitIdx);
            return true;
        }

        private static int FindAbnoOptionIndex(PlayerEmotionOfferDto offer, SephirahType sephirah, int id)
        {
            for (int i = 0; i < offer.Options.Count; i++)
            {
                if (offer.Options[i].CardId == id && offer.Options[i].Sephirah == (int)sephirah)
                {
                    return i;
                }
            }
            return -1;
        }

        private static int FindEgoOptionIndex(PlayerEmotionOfferDto offer, int cardId)
        {
            for (int i = 0; i < offer.Options.Count; i++)
            {
                if (offer.Options[i].CardId == cardId)
                {
                    return i;
                }
            }
            return -1;
        }

        private static void ReleaseLoopSoundAndRestoreBgm(LevelUpUI ui)
        {
            try
            {
                BattleSoundManager.Instance?.SetBgmVolumeRatio(1f);
                if (LoopSoundField != null)
                {
                    var loop = LoopSoundField.GetValue(ui) as BattleEffectSound;
                    if (loop != null && loop.gameObject != null)
                    {
                        loop.Release();
                    }
                    LoopSoundField.SetValue(ui, null);
                }
            }
            catch
            {
                // Ignore sound cleanup errors
            }
        }
    }
}
