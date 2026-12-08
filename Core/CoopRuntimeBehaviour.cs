using RuinaSimpleCoop.Features.BattleSync;
using RuinaSimpleCoop.Features.EmotionEgo;
using RuinaSimpleCoop.Features.Lobby;
using RuinaSimpleCoop.Features.Save;
using RuinaSimpleCoop.Features.StageSync;
using RuinaSimpleCoop.UI;
using UnityEngine;

namespace RuinaSimpleCoop.Core
{
    public class CoopRuntimeBehaviour : MonoBehaviour
    {
        private CoopOverlayGui _overlayGui;

        private void Awake()
        {
            // Keep both Host & Client ticking smoothly even when window is unfocused (essential for 2-window testing & alt-tab)
            Application.runInBackground = true;
            _overlayGui = new CoopOverlayGui();
        }

        private void Update()
        {
            HostLobbyBackupService.TryRecoverCrashBackupIfPresent();
            CoopLobbyManager.Tick();
            StageSyncService.TickClient();
            BattleTurnSyncService.TickHost();
            BattleTurnSyncService.TickClient();
            NativeLevelUpUiBridge.Tick();

            var cfg = CoopSessionState.Config;
            KeyCode toggleKey = cfg != null ? cfg.ToggleMenuKey : KeyCode.F6;

            if (Input.GetKeyDown(toggleKey))
            {
                CoopSessionState.IsMenuOpen = !CoopSessionState.IsMenuOpen;
            }
        }

        private void OnGUI()
        {
            CoopReadyHudOverlay.Draw();
            BattleHudOverlay.Draw();
            CoopEmotionPickerOverlay.Draw();
            _overlayGui?.Draw();
        }

        private void OnApplicationQuit()
        {
            CoopLobbyManager.Shutdown();
        }

        private void OnDestroy()
        {
            CoopLobbyManager.Shutdown();
        }
    }
}
