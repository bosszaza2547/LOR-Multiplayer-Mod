using System.Collections.Generic;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.EmotionEgo;
using RuinaSimpleCoop.Network.Packets;
using UnityEngine;

namespace RuinaSimpleCoop.UI
{
    /// <summary>
    /// IMGUI overlay for Per-Player 1-of-3 Abnormality &amp; E.G.O selection.
    /// Only pops up for players with an active pending offer (never for spectators or dead players).
    /// </summary>
    public static class CoopEmotionPickerOverlay
    {
        private static readonly Dictionary<string, int> SelectedTargetByPlayer =
            new Dictionary<string, int>();
        private static readonly Vector2[] DescScrolls = new Vector2[3];

        private static GUIStyle _boxStyle;
        private static GUIStyle _cardStyle;
        private static GUIStyle _titleStyle;
        private static GUIStyle _cardTitleStyle;
        private static GUIStyle _descStyle;
        private static GUIStyle _bannerStyle;

        public static void Draw()
        {
            if (CoopSessionState.Role == CoopRole.Offline) return;

            var batch = PerPlayerEmotionService.ActiveOfferBatch;
            string statusText = PerPlayerEmotionService.StatusBannerText;

            if (batch == null && string.IsNullOrEmpty(statusText))
            {
                return;
            }

            EnsureStyles();

            if (NativeLevelUpUiBridge.IsAwaitingTargetSelection)
            {
                DrawTargetUnitModal(NativeLevelUpUiBridge.PendingTargetOffer, NativeLevelUpUiBridge.PendingTargetCardTitle);
                return;
            }

            var localOffers = PerPlayerEmotionService.GetPendingLocalOffers();
            if (localOffers.Count > 0)
            {
                if (NativeLevelUpUiBridge.IsDrivingNativeUi)
                {
                    DrawNativeCompanionBar(batch, localOffers[0], localOffers.Count);
                }
                else
                {
                    DrawPickerModal(batch, localOffers[0], localOffers.Count);
                }
            }
            else if (!string.IsNullOrEmpty(statusText))
            {
                // Spectators, dead players, or players who already picked see only a small non-blocking banner
                DrawWaitingBanner(statusText);
            }
        }

        private static void DrawTargetUnitModal(PlayerEmotionOfferDto offer, string cardTitle)
        {
            if (offer == null) return;

            float width = 440f;
            float height = 110f + offer.AliveUnitIndices.Count * 40f;
            Rect rect = new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f, width, height);

            GUI.Box(rect, GUIContent.none, _boxStyle);
            GUILayout.BeginArea(new Rect(rect.x + 16f, rect.y + 14f, rect.width - 32f, rect.height - 28f));

            GUILayout.Label($"Select Librarian for: {cardTitle}", _titleStyle);
            GUILayout.Space(8f);

            for (int u = 0; u < offer.AliveUnitIndices.Count; u++)
            {
                int unitIdx = offer.AliveUnitIndices[u];
                string unitName = u < offer.AliveUnitNames.Count ? offer.AliveUnitNames[u] : $"Unit #{unitIdx}";
                if (GUILayout.Button(unitName, GUILayout.Height(34f)))
                {
                    SelectedTargetByPlayer[offer.PlayerId] = unitIdx;
                    NativeLevelUpUiBridge.ConfirmTargetSelection(unitIdx);
                }
            }

            GUILayout.Space(6f);
            if (GUILayout.Button("Back (Choose Another Card)", GUILayout.Height(26f)))
            {
                NativeLevelUpUiBridge.CancelTargetSelection();
            }

            GUILayout.EndArea();
        }

        private static void DrawNativeCompanionBar(
            EmotionOfferBatchPacket batch,
            PlayerEmotionOfferDto offer,
            int remainingLocalOffers)
        {
            bool hasMultiUnits = offer.AliveUnitIndices.Count > 1;
            bool isHost = CoopSessionState.Role == CoopRole.Host;
            float width = Mathf.Min(680f, Screen.width - 40f);
            float height = (hasMultiUnits ? 76f : 44f) + (isHost ? 26f : 0f);
            Rect rect = new Rect((Screen.width - width) * 0.5f, 12f, width, height);

            GUI.Box(rect, GUIContent.none, _bannerStyle);
            GUILayout.BeginArea(new Rect(rect.x + 12f, rect.y + 8f, rect.width - 24f, rect.height - 16f));

            string floorName = ((SephirahType)offer.FloorAffinity).ToString();
            string takeoverTag = offer.IsTakenOverByHost ? $"  [HOST TAKEOVER: {offer.PlayerName}]" : "";
            string queueTag = remainingLocalOffers > 1 ? $"  (+{remainingLocalOffers - 1} more)" : "";
            GUILayout.Label($"Floor Affinity: {floorName}{takeoverTag}{queueTag}", _titleStyle);

            if (hasMultiUnits)
            {
                int chosenTargetIdx = ResolveSelectedTarget(offer);
                GUILayout.BeginHorizontal();
                GUILayout.Label("Target Unit:", GUILayout.Width(86f));
                for (int u = 0; u < offer.AliveUnitIndices.Count; u++)
                {
                    int unitIdx = offer.AliveUnitIndices[u];
                    string unitName = u < offer.AliveUnitNames.Count ? offer.AliveUnitNames[u] : $"Unit #{unitIdx}";
                    bool isSelected = chosenTargetIdx == unitIdx;
                    Color prev = GUI.backgroundColor;
                    if (isSelected) GUI.backgroundColor = new Color(0.35f, 0.85f, 0.45f);
                    if (GUILayout.Button(isSelected ? $"[Target] {unitName}" : unitName, GUILayout.Height(24f)))
                    {
                        SelectedTargetByPlayer[offer.PlayerId] = unitIdx;
                    }
                    GUI.backgroundColor = prev;
                }
                GUILayout.EndHorizontal();
            }

            if (isHost)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(PerPlayerEmotionService.StatusBannerText ?? "");
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Auto-Pick Remaining", GUILayout.Width(150f), GUILayout.Height(22f)))
                {
                    PerPlayerEmotionService.HostForceAutoPickRemaining();
                }
                GUILayout.EndHorizontal();
            }

            GUILayout.EndArea();
        }

        private static void DrawPickerModal(
            EmotionOfferBatchPacket batch,
            PlayerEmotionOfferDto offer,
            int remainingLocalOffers)
        {
            float width = Mathf.Min(880f, Screen.width - 40f);
            float height = Mathf.Min(430f, Screen.height - 80f);
            Rect rect = new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f, width, height);

            GUI.Box(rect, GUIContent.none, _boxStyle);
            GUILayout.BeginArea(new Rect(rect.x + 14f, rect.y + 12f, rect.width - 28f, rect.height - 24f));

            bool isEgo = batch.Kind == EmotionOfferKind.Ego;
            string kindTitle = isEgo ? "E.G.O PAGE SELECTION (1 of 3)" : "ABNORMALITY PAGE SELECTION (1 of 3)";
            string floorName = ((SephirahType)offer.FloorAffinity).ToString();
            string takeoverTag = offer.IsTakenOverByHost ? $"  [HOST TAKEOVER: {offer.PlayerName}]" : "";

            GUILayout.Label(
                $"{kindTitle}  —  Floor: {floorName}  (Team Emotion Lv.{batch.TeamEmotionLevel}){takeoverTag}",
                _titleStyle);

            if (remainingLocalOffers > 1)
            {
                GUILayout.Label($"({remainingLocalOffers} selections queued for you / takeover units)");
            }

            GUILayout.Space(6f);

            // Target selector when player owns more than 1 alive unit (Main + Assistant)
            int chosenTargetIdx = ResolveSelectedTarget(offer);
            if (offer.AliveUnitIndices.Count > 1)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Target Unit (for single-target / E.G.O):", GUILayout.Width(250f));
                for (int u = 0; u < offer.AliveUnitIndices.Count; u++)
                {
                    int unitIdx = offer.AliveUnitIndices[u];
                    string unitName = u < offer.AliveUnitNames.Count ? offer.AliveUnitNames[u] : $"Unit #{unitIdx}";
                    bool isSelected = chosenTargetIdx == unitIdx;
                    Color prev = GUI.backgroundColor;
                    if (isSelected) GUI.backgroundColor = new Color(0.35f, 0.85f, 0.45f);
                    if (GUILayout.Button(isSelected ? $"[Selected] {unitName}" : unitName, GUILayout.Height(26f)))
                    {
                        chosenTargetIdx = unitIdx;
                        SelectedTargetByPlayer[offer.PlayerId] = unitIdx;
                    }
                    GUI.backgroundColor = prev;
                }
                GUILayout.EndHorizontal();
                GUILayout.Space(6f);
            }

            // 1-of-3 Card Columns
            GUILayout.BeginHorizontal();
            int count = offer.Options.Count;
            for (int i = 0; i < count; i++)
            {
                var opt = offer.Options[i];
                Color prevBg = GUI.backgroundColor;
                if (isEgo)
                {
                    GUI.backgroundColor = new Color(0.95f, 0.78f, 0.30f);
                }
                else
                {
                    GUI.backgroundColor = opt.MentalState == (int)MentalState.Negative
                        ? new Color(0.88f, 0.38f, 0.38f)
                        : new Color(0.42f, 0.82f, 0.55f);
                }

                GUILayout.BeginVertical(_cardStyle, GUILayout.ExpandHeight(true), GUILayout.Width((rect.width - 52f) / Mathf.Max(1, count)));
                GUI.backgroundColor = prevBg;

                string badge = isEgo
                    ? "[E.G.O]"
                    : (opt.MentalState == (int)MentalState.Negative ? "[Breakdown]" : "[Awakening]");
                string targetBadge = isEgo
                    ? "Personal E.G.O"
                    : ((EmotionTargetType)opt.TargetType == EmotionTargetType.SelectOne ? "Single Unit" : "All Your Units");

                GUILayout.Label($"{badge}  {opt.Title}", _cardTitleStyle);
                GUILayout.Label($"Target: {targetBadge}");
                GUILayout.Space(4f);

                int scrollIdx = i < DescScrolls.Length ? i : 0;
                DescScrolls[scrollIdx] = GUILayout.BeginScrollView(DescScrolls[scrollIdx], GUILayout.ExpandHeight(true));
                GUILayout.Label(string.IsNullOrEmpty(opt.Description) ? "(No description)" : opt.Description, _descStyle);
                GUILayout.EndScrollView();

                GUILayout.Space(6f);
                if (GUILayout.Button("Select", GUILayout.Height(32f)))
                {
                    PerPlayerEmotionService.SubmitLocalChoice(offer.PlayerId, i, chosenTargetIdx);
                }

                GUILayout.EndVertical();
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            GUILayout.Label(PerPlayerEmotionService.StatusBannerText ?? "");
            GUILayout.FlexibleSpace();
            if (CoopSessionState.Role == CoopRole.Host && GUILayout.Button("Auto-Pick Remaining", GUILayout.Width(160f), GUILayout.Height(24f)))
            {
                PerPlayerEmotionService.HostForceAutoPickRemaining();
            }
            GUILayout.EndHorizontal();

            GUILayout.EndArea();
        }

        private static void DrawWaitingBanner(string statusText)
        {
            float width = 460f;
            float height = CoopSessionState.Role == CoopRole.Host ? 66f : 38f;
            Rect rect = new Rect((Screen.width - width) * 0.5f, 16f, width, height);

            GUI.Box(rect, GUIContent.none, _bannerStyle);
            GUILayout.BeginArea(new Rect(rect.x + 10f, rect.y + 8f, rect.width - 20f, rect.height - 16f));
            GUILayout.Label(statusText, _titleStyle);
            if (CoopSessionState.Role == CoopRole.Host && PerPlayerEmotionService.IsSessionActive)
            {
                if (GUILayout.Button("Force Auto-Pick Remaining", GUILayout.Height(22f)))
                {
                    PerPlayerEmotionService.HostForceAutoPickRemaining();
                }
            }
            GUILayout.EndArea();
        }

        public static int ResolveSelectedTarget(PlayerEmotionOfferDto offer)
        {
            if (offer == null || offer.AliveUnitIndices == null || offer.AliveUnitIndices.Count == 0)
            {
                return -1;
            }

            if (SelectedTargetByPlayer.TryGetValue(offer.PlayerId, out int saved) &&
                offer.AliveUnitIndices.Contains(saved))
            {
                return saved;
            }

            int fallback = offer.AliveUnitIndices[0];
            SelectedTargetByPlayer[offer.PlayerId] = fallback;
            return fallback;
        }

        private static void EnsureStyles()
        {
            if (_boxStyle != null) return;

            _boxStyle = new GUIStyle(GUI.skin.box);
            _boxStyle.normal.background = MakeTex(2, 2, new Color(0.08f, 0.08f, 0.11f, 0.94f));

            _cardStyle = new GUIStyle(GUI.skin.box);
            _cardStyle.normal.background = MakeTex(2, 2, new Color(0.15f, 0.15f, 0.20f, 0.95f));
            _cardStyle.padding = new RectOffset(10, 10, 10, 10);

            _bannerStyle = new GUIStyle(GUI.skin.box);
            _bannerStyle.normal.background = MakeTex(2, 2, new Color(0.10f, 0.10f, 0.14f, 0.90f));

            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 14,
                alignment = TextAnchor.MiddleCenter
            };
            _titleStyle.normal.textColor = new Color(1f, 0.92f, 0.65f);

            _cardTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 13,
                wordWrap = true
            };
            _cardTitleStyle.normal.textColor = Color.white;

            _descStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                wordWrap = true
            };
            _descStyle.normal.textColor = new Color(0.92f, 0.92f, 0.92f);
        }

        private static Texture2D MakeTex(int width, int height, Color col)
        {
            Color[] pix = new Color[width * height];
            for (int i = 0; i < pix.Length; i++) pix[i] = col;
            var tex = new Texture2D(width, height);
            tex.SetPixels(pix);
            tex.Apply();
            return tex;
        }
    }
}
