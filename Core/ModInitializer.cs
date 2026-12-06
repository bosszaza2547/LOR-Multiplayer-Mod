using System;
using System.Reflection;
using HarmonyLib;
using RuinaSimpleCoop.Config;
using RuinaSimpleCoop.Features.Roster;
using UnityEngine;

namespace RuinaSimpleCoop.Core
{
    public class RuinaSimpleCoopInitializer : ModInitializer
    {
        private const string HarmonyId = "local.ruinasimplecoop";
        private static bool _initialized;

        public override void OnInitializeMod()
        {
            if (_initialized) return;
            _initialized = true;

            try
            {
                var config = ModConfig.Load();
                CoopSessionState.Initialize(config);

                var harmony = new Harmony(HarmonyId);
                harmony.PatchAll(Assembly.GetExecutingAssembly());

                var hostObj = new GameObject("RuinaSimpleCoop_Runtime");
                UnityEngine.Object.DontDestroyOnLoad(hostObj);
                hostObj.AddComponent<CoopRuntimeBehaviour>();

                string resolvedPackageId = ReplicaPagesService.PackageId;
                Debug.Log($"[RuinaSimpleCoop] Initialized successfully (PackageId: {resolvedPackageId}, Toggle Menu: {config.ToggleMenuKey}).");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[RuinaSimpleCoop] Initialization failed: {ex}");
            }
        }
    }
}
