using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.BattleSync;
using UnityEngine;

namespace RuinaSimpleCoop.UI
{
    /// <summary>
    /// Mode 2 (In-Battle) compact Co-op HUD showing per-player Ready indicators (Red/Green)
    /// for BOTH Host and Client, Host Start Turn button (never blocked by Ready state),
    /// Host Scene-Ready Barrier status + Force Start, and Reconnect status banners.
    /// </summary>
    public static class BattleHudOverlay
    {
        private static readonly Color ReadyGreen = new Color(0.28f, 0.92f, 0.40f);
        private static readonly Color NotReadyRed = new Color(0.95f, 0.34f, 0.34f);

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

            bool isHost = CoopSessionState.Role == CoopRole.Host;
            int readyScenes = 0;
            int expectedScenes = 0;
            bool waitingBarrier = isHost && BattleTurnSyncService.IsHostWaitingForClientScenes(out readyScenes, out expectedScenes);
            bool isPicking = BattleTurnSyncService.IsInCardSelectionPhase;
            bool canToggleReady = !CoopSessionState.IsSpectatorMode && (isPicking || !waitingBarrier);

            int playerCount = CoopSessionState.Players.Count;
            float extraButtonsHeight = 0f;
            if (waitingBarrier) extraButtonsHeight += 48f;
            if (isPicking)
            {
                extraButtonsHeight += isHost ? 66f : 36f;
            }

            float width = 256f;
            float height = 66f + (playerCount * 22f) + extraButtonsHeight;
            float x = Screen.width - width - 14f;
            float y = 14f;

            GUI.Box(new Rect(x, y, width, height), "");

            GUILayout.BeginArea(new Rect(x + 8f, y + 6f, width - 16f, height - 12f));

            var stage = StageController.Instance;
            int round = stage != null ? stage.RoundTurn : 0;
            int speed = BattleRngAndSpeedService.GetCurrentTimeLevel();
            string roleTag = isHost ? "HOST" : "CLIENT";

            GUILayout.Label($"<b>Co-op Battle ({roleTag})</b>  |  R{round}  |  {speed}x");
            GUILayout.Label(waitingBarrier
                ? $"Syncing Clients ({readyScenes}/{expectedScenes})..."
                : (isPicking ? "Phase: Card Selection" : "Phase: Combat / Resolving"));

            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                var p = CoopSessionState.Players[i];
                if (p == null) continue;

                string rolePrefix = p.IsHost ? "[H] " : "";
                string badge;
                Color prevColor = GUI.color;

                if (p.IsTakenOverByHost && !p.IsConnected)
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
                    GUI.color = ReadyGreen;
                    badge = "[READY]";
                }
                else
                {
                    GUI.color = NotReadyRed;
                    badge = "[NOT READY]";
                }

                GUILayout.BeginHorizontal();
                GUILayout.Label($"{rolePrefix}{p.PlayerName ?? "Player"}", GUILayout.Width(138f));
                GUILayout.FlexibleSpace();
                GUILayout.Label(badge);
                GUILayout.EndHorizontal();

                GUI.color = prevColor;
            }

            if (waitingBarrier)
            {
                GUILayout.Space(4f);
                if (GUILayout.Button("Force Start Round (Host)", GUILayout.Height(26f)))
                {
                    BattleTurnSyncService.HostForceStartBattleScene();
                }
            }

            if (isPicking)
            {
                GUILayout.Space(4f);

                // Both Host and Client get the advisory Red/Green Ready toggle button
                if (canToggleReady)
                {
                    var local = CoopSessionState.GetLocalPlayer();
                    bool isReady = local != null && local.IsBattleReady;
                    Color prevColor = GUI.color;
                    GUI.color = isReady ? ReadyGreen : NotReadyRed;
                    if (GUILayout.Button(isReady ? "READY (ON)" : "NOT READY (OFF)", GUILayout.Height(26f)))
                    {
                        BattleTurnSyncService.SetLocalBattleReady(!isReady);
                    }
                    GUI.color = prevColor;
                }

                // Host can always start the turn immediately regardless of Ready status
                if (isHost)
                {
                    GUILayout.Space(3f);
                    if (GUILayout.Button("Start Turn (Host)", GUILayout.Height(26f)))
                    {
                        BattleTurnSyncService.HostTriggerStartTurnFromHud();
                    }
                }
            }

            GUILayout.EndArea();
        }
    }
}
