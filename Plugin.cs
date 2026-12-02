using BepInEx;
using BepInEx.Logging;

namespace tijlovichy .FoliageVision
{
    // The first string is your plugin's GUID — it MUST be unique across all mods.
    // Convention: AuthorName.ModName (reverse-domain style).
    [BepInPlugin("tijlovichy .FoliageVision", "FoliageVision", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        public static ManualLogSource LogSource;

        // BaseUnityPlugin inherits MonoBehaviour, so you can use Awake(), Update(), etc.
        private void Awake()
        {
            LogSource = Logger;
            LogSource.LogInfo("FoliageVision loaded!");
        }
    }
}
