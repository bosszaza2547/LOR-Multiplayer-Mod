using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.BattleSync;
using UnityEngine;

namespace RuinaSimpleCoop.UI
{
    /// <summary>
    /// Compact in-battle Co-op HUD showing per-player Ready indicators,
    /// Client READY toggle (indicator only), Host Start Turn button,
    /// and Reconnect / Disconnect Takeover status banners.
    /// </summary>
    public static class BattleHudOverlay
    {
        public static void Draw()
        {
            if (CoopSessionState.Role == CoopRole.Offline) return;

            if (CoopSessionState.Role == CoopRole.Client && CoopSessionState.IsWaitingForBattleEnd)
            {
                GUI.depth = -920;
                GUI.Box(
                    new Rect(Screen.width * 0.5f - 230f, 12f, 460f, 34f),
                    "RECONNECTED — Waiting for Host's battle to finish (units auto-restore)");
                return;
            }

            if (!BattleTurnSyncService.IsBattleActive) return;

            GUI.depth = -910;
            bool isPicking = BattleTurnSyncService.IsInCardSelectionPhase;
            int playerCount = CoopSessionState.Players.Count;

            float width = 250f;
            float height = 66f + (playerCount * 22f) + (isPicking ? 36f : 0f);
            float x = Screen.width - width - 14f;
            float y = 14f;

            GUI.Box(new Rect(x, y, width, height), "");

            GUILayout.BeginArea(new Rect(x + 8f, y + 6f, width - 16f, height - 12f));

            var stage = StageController.Instance;
            int round = stage != null ? stage.RoundTurn : 0;
            int speed = BattleRngAndSpeedService.GetCurrentTimeLevel();
            string roleTag = CoopSessionState.Role == CoopRole.Host ? "HOST" : "CLIENT";

            GUILayout.Label($"<b>Co-op Battle ({roleTag})</b>  |  R{round}  |  {speed}x");
            GUILayout.Label(isPicking ? "Phase: Card Selection" : "Phase: Combat / Resolving");

            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                var p = CoopSessionState.Players[i];
                string badge;
                Color prevColor = GUI.color;

                if (p.IsHost)
                {
                    GUI.color = new Color(1f, 0.9f, 0.45f);
                    badge = "[HOST]";
                }
                else if (p.IsTakenOverByHost && !p.IsConnected)
                {
                    GUI.color = new Color(1f, 0.55f, 0.25f);
                    badge = "[DC: HOST]";
                }
                else if (p.IsWaitingForBattleEnd)
                {
                    GUI.color = new Color(0.55f, 0.85f, 1f);
                    badge = "[WAITING]";
                }
                else if (p.IsBattleReady)
                {
                    GUI.color = new Color(0.35f, 1f, 0.45f);
                    badge = "[READY]";
                }
                else
                {
                    GUI.color = new Color(0.8f, 0.8f, 0.8f);
                    badge = "[PICKING]";
                }

                GUILayout.BeginHorizontal();
                GUILayout.Label(p.PlayerName ?? "Player", GUILayout.Width(135f));
                GUILayout.FlexibleSpace();
                GUILayout.Label(badge);
                GUILayout.EndHorizontal();

                GUI.color = prevColor;
            }

            if (isPicking)
            {
                GUILayout.Space(4f);
                if (CoopSessionState.Role == CoopRole.Host)
                {
                    if (GUILayout.Button("Start Turn (Host)", GUILayout.Height(26f)))
                    {
                        BattleTurnSyncService.HostTriggerStartTurnFromHud();
                    }
                }
                else if (!CoopSessionState.IsSpectatorMode)
                {
                    var local = CoopSessionState.GetLocalPlayer();
                    bool isReady = local != null && local.IsBattleReady;
                    Color prevColor = GUI.color;
                    GUI.color = isReady ? new Color(0.35f, 1f, 0.45f) : Color.white;
                    if (GUILayout.Button(isReady ? "READY (ON) — Click to Cancel" : "Click when READY", GUILayout.Height(26f)))
                    {
                        BattleTurnSyncService.SetLocalBattleReady(!isReady);
                    }
                    GUI.color = prevColor;
                }
            }

            GUILayout.EndArea();
        }
    }
}
