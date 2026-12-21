using System;
using MuMech;
using UnityEngine;

namespace MJSSTO
{
    // The SSTO panel as a native MechJeb window. MechJeb scans every loaded
    // assembly for ComputerModule subclasses, instantiates each type that has
    // a (MechJebCore) constructor, and draws enabled DisplayModules in its own
    // window flow - so this appears in MechJeb's window list without Harmony
    // and without touching MechJeb's code. The standalone KSPAddon windows in
    // Pilot.cs / EditorPanel.cs remain as a fallback for ships without MechJeb;
    // they stand down whenever this module is present.
    public sealed class MechJebModuleSSTO : DisplayModule
    {
        public MechJebModuleSSTO(MechJebCore core) : base(core)
        {
        }

        public override string GetName() => "SSTO: оценка и автопилот";

        // No icon of this name ships with MechJeb; the toolbar falls back to
        // its question-mark texture, which is fine for a third-party module.
        public override string IconName() => "SSTO";

        public override void OnLoad(ConfigNode local, ConfigNode type, ConfigNode global)
        {
            bool firstRun = global == null ||
                            (!global.HasValue("enabledEditor") &&
                             !global.HasValue("enabledFlight") &&
                             !global.HasValue("enabled"));
            base.OnLoad(local, type, global);
            if (firstRun)
            {
                // Visible from the very first run; after that MechJeb persists
                // the per-scene choice made with the window's close button.
                Enabled = true;
                ShowInEditor = true;
            }
        }

        protected override GUILayoutOption[] WindowOptions() =>
            new GUILayoutOption[] { GUILayout.Width(470) };

        protected override void WindowGUI(int windowID)
        {
            try
            {
                if (HighLogic.LoadedSceneIsEditor)
                {
                    EditorPanel panel = EditorPanel.Instance;
                    if (panel != null) panel.Draw();
                    else GUILayout.Label("Окно оценки не готово.");
                }
                else
                {
                    PilotWindow pilot = PilotWindow.Instance;
                    if (pilot != null) pilot.Draw();
                    else GUILayout.Label("Окно автопилота не готово.");
                }
            }
            catch (Exception e)
            {
                GUILayout.Label("Ошибка окна SSTO: " + e.Message);
                Debug.LogWarning("[MJSSTO] window failed: " + e);
            }
            base.WindowGUI(windowID); // close button + dragging
        }
    }
}
