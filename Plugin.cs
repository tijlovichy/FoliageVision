using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace tijlovichy.FoliageVision
{
    [BepInPlugin("tijlovichy.FoliageVision", "FoliageVision", "1.0.0")]
    [BepInDependency("me.sol.sain")] // only load if SAIN is present, and after it
    public class Plugin : BaseUnityPlugin
    {
        public static ManualLogSource LogSource;

        private void Awake()
        {
            LogSource = Logger;
            Settings.Bind(Config);                              // F12 settings, before any patch can read them
            new Harmony("tijlovichy.FoliageVision").PatchAll(); // activate all our hooks
            LogSource.LogInfo("FoliageVision loaded!");
        }
    }
}