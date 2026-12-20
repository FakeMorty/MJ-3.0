using System;
using HarmonyLib;
using MuMech;
using UnityEngine;

namespace MJAircraftDiagnostics
{
    // Observe an existing call only; do not call GetAutolandTargetVector ourselves.
    internal static class Observation
    {
        internal static MechJebModuleSpaceplaneAutopilot Source;
        internal static Vector3d Target;
        internal static float Time;
        internal static MechJebModuleSpaceplaneAutopilot.AutolandApproachState State;
        internal static CelestialBody Body;
        internal static string Runway;

        internal static void Clear() { Source = null; }
    }

    [HarmonyPatch(typeof(MechJebModuleSpaceplaneAutopilot), nameof(MechJebModuleSpaceplaneAutopilot.GetAutolandTargetVector))]
    internal static class TargetObservationPatch
    {
        private static void Postfix(MechJebModuleSpaceplaneAutopilot __instance, Vector3d __result)
        {
            // No calculations, control commands, or mutations of MechJeb state here.
            try
            {
                if (!__instance.Enabled || __instance.runway.body == null) return;
                Observation.Source = __instance;
                Observation.Target = __result;
                Observation.Time = UnityEngine.Time.realtimeSinceStartup;
                Observation.State = __instance.approachState;
                Observation.Body = __instance.runway.body;
                Observation.Runway = __instance.runway.name;
            }
            catch (Exception e) { Debug.LogWarning("[MJAircraftDiagnostics] Observation failed: " + e.Message); }
        }
    }

    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public sealed class DiagnosticsWindow : MonoBehaviour
    {
        private const string HarmonyId = "unofficial.mjaircraftdiagnostics.observer";
        private Harmony harmony;
        private Rect window = new Rect(40, 100, 360, 280);
        private bool visible = true;

        private void Start()
        {
            try
            {
                harmony = new Harmony(HarmonyId);
                harmony.PatchAll(typeof(DiagnosticsWindow).Assembly);
            }
            catch (Exception e)
            {
                Debug.LogError("[MJAircraftDiagnostics] Harmony patch failed: " + e);
                if (harmony != null) harmony.UnpatchAll(HarmonyId);
                harmony = null;
            }
        }

        private void OnDestroy()
        {
            if (harmony != null) harmony.UnpatchAll(HarmonyId);
            Observation.Clear();
        }

        private void OnGUI()
        {
            if (GUI.Button(new Rect(40, 65, 180, 25), "MJ Aircraft Diagnostics")) visible = !visible;
            if (visible) window = GUILayout.Window(724695, window, DrawWindow, "MJ Aircraft Diagnostics");
        }

        private void DrawWindow(int id)
        {
            try { DrawTelemetry(); }
            catch (Exception e) { GUILayout.Label("Диагностика недоступна: " + e.Message); }
            GUI.DragWindow();
        }

        private void DrawTelemetry()
        {
            if (harmony == null) { GUILayout.Label("Ошибка Harmony; см. KSP.log"); return; }
            Vessel vessel = FlightGlobals.ActiveVessel;
            if (vessel == null) { Observation.Clear(); GUILayout.Label("Нет активного аппарата"); return; }
            MechJebCore core = vessel.GetMasterMechJeb();
            if (core == null) { Observation.Clear(); GUILayout.Label("MechJeb недоступен на аппарате"); return; }
            var ap = core.GetComputerModule<MechJebModuleSpaceplaneAutopilot>();
            if (ap == null) { Observation.Clear(); GUILayout.Label("Самолётный режим недоступен"); return; }
            GUILayout.Label("ВПП: " + (ap.runway.body == null ? "не выбрана / неизвестна" : ap.runway.name));
            if (!ap.Enabled)
            {
                Observation.Clear();
                GUILayout.Label("Самолётная автопосадка выключена");
            }
            else
            {
                GUILayout.Label("Стадия: " + ap.approachState + " — " + ap.AutolandApproachStateToHumanReadableDescription());
                DrawTarget(ap, core);
                var pilot = ap.Autopilot;
                if (pilot != null)
                {
                    GUILayout.Label(string.Format("Целевая скорость: {0:F1} м/с", pilot.SpeedTarget));
                    GUILayout.Label(string.Format("Целевая вертикальная скорость: {0:F1} м/с", pilot.VertSpeedTarget));
                }
            }
            GUILayout.Label(string.Format("Высота ASL: {0:F0} м", core.VesselState.altitudeASL.Value));
            GUILayout.Label(string.Format("Скорость относительно поверхности: {0:F1} м/с", core.VesselState.speedSurface.Value));
            GUILayout.Label(string.Format("Вертикальная скорость: {0:F1} м/с", core.VesselState.speedVertical.Value));
        }

        private static void DrawTarget(MechJebModuleSpaceplaneAutopilot ap, MechJebCore core)
        {
            float age = UnityEngine.Time.realtimeSinceStartup - Observation.Time;
            if (Observation.Source != ap || Observation.Body != ap.runway.body || Observation.Runway != ap.runway.name ||
                Observation.State != ap.approachState || age < 0 || age > 1f)
            {
                GUILayout.Label("Цель / расстояние: нет свежего наблюдения");
                return;
            }
            // Same runway-plane projection and ASL convention as MechJeb 2.15.4.1.
            Vector3d up = ap.runway.Up();
            Vector3d delta = Observation.Target - core.VesselState.CoM;
            double lateral = (delta - Vector3d.Dot(delta, up) * up).magnitude;
            ap.runway.body.GetLatLonAlt(Observation.Target, out double lat, out double lon, out double altitude);
            GUILayout.Label(string.Format("До следующей точки (по горизонтали): {0:F0} м", lateral));
            GUILayout.Label(string.Format("Целевая высота ASL: {0:F0} м", altitude));
            GUILayout.Label(string.Format("Возраст наблюдения: {0:F1} с", age));
        }
    }
}
