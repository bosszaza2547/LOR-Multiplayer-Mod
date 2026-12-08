using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.BattleSync;
using RuinaSimpleCoop.Features.Lobby;
using UnityEngine;

namespace RuinaSimpleCoop.UI
{
    /// <summary>
    /// Mode 1 (Out-of-Battle / Prep) advisory Ready HUD shown in the top-right corner
    /// during Main Screen, Loadout Editing, and Battle Setting.
    /// Both Host and Client can toggle Ready (Green) / Not Ready (Red) freely;
    /// purely informational and never blocks Host from starting a stage.
    /// Automatically resets and hands off to BattleHudOverlay (Mode 2) when battle starts.
    /// </summary>
    public static class CoopReadyHudOverlay
    {
        private static readonly Color ReadyGreen = new Color(0.28f, 0.92f, 0.40f);
        private static readonly Color NotReadyRed = new Color(0.95f, 0.34f, 0.34f);

        public static void Draw()
        {
            if (CoopSessionState.Role == CoopRole.Offline) return;
            if (BattleTurnSyncService.IsBattleActive) return;
            if (CoopSessionState.Role == CoopRole.Client && CoopSessionState.IsWaitingForBattleEnd) return;

            var local = CoopSessionState.GetLocalPlayer();
            if (local == null) return;

            GUI.depth = -905;

            int playerCount = CoopSessionState.Players.Count;
            float width = 246f;
            float height = 64f + (playerCount * 22f) + 34f;
            float x = Screen.width - width - 14f;
            float y = 14f;

            GUI.Box(new Rect(x, y, width, height), "");

            GUILayout.BeginArea(new Rect(x + 8f, y + 6f, width - 16f, height - 12f));

            string roleTag = CoopSessionState.Role == CoopRole.Host ? "HOST" : "CLIENT";
            GUILayout.Label($"<b>Co-op Prep ({roleTag})</b>");
            GUILayout.Label("Ready Status (Info Only)");

            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                var p = CoopSessionState.Players[i];
                if (p == null) continue;

                Color prev = GUI.color;
                GUI.color = p.IsReady ? ReadyGreen : NotReadyRed;

                string rolePrefix = p.IsHost ? "[H] " : "";
                string badge = p.IsReady ? "[READY]" : "[NOT READY]";

                GUILayout.BeginHorizontal();
                GUILayout.Label($"{rolePrefix}{p.PlayerName ?? "Player"}", GUILayout.Width(138f));
                GUILayout.FlexibleSpace();
                GUILayout.Label(badge);
                GUILayout.EndHorizontal();

                GUI.color = prev;
            }

            GUILayout.Space(4f);

            Color prevBtn = GUI.color;
            bool isReady = local.IsReady;
            GUI.color = isReady ? ReadyGreen : NotReadyRed;
            string btnText = isReady ? "READY (ON)" : "NOT READY (OFF)";
            if (GUILayout.Button(btnText, GUILayout.Height(26f)))
            {
                CoopLobbyManager.SetLocalReady(!isReady);
            }
            GUI.color = prevBtn;

            GUILayout.EndArea();
        }
    }
}
