using System;
using UnityEngine;

namespace MJSSTO
{
    // Read-only capability panel in SPH/VAB. It never modifies the ship:
    // it scans parts, runs Assessment.Evaluate and prints the verdict with
    // formulas and assumptions.
    [KSPAddon(KSPAddon.Startup.Editor, false)]
    public sealed class EditorPanel : MonoBehaviour
    {
        private Rect window = new Rect(430, 110, 470, 430);
        private bool visible = true;
        private Vector2 scroll;
        private float lastScan = -10f;
        private Assessment.Result cached;

        private void OnGUI()
        {
            if (GUI.Button(new Rect(230, 65, 190, 25), "MJ SSTO — оценка")) visible = !visible;
            if (visible)
                window = GUILayout.Window(724696, window, DrawWindow, "SSTO: оценка корабля (только чтение)");
        }

        private void DrawWindow(int id)
        {
            try { Draw(); }
            catch (Exception e) { GUILayout.Label("Ошибка оценки: " + e.Message); }
            GUI.DragWindow();
        }

        private void Draw()
        {
            GUILayout.Label("Цель по умолчанию: 80 км, наклонение 0° (в редакторе поле не редактируется).");
            GUILayout.Label("Формулы и допущения печатаются рядом с числами. Оценка не обещает успешный SSTO.");
            GUILayout.Space(4);

            if (cached == null || Time.realtimeSinceStartup - lastScan > 0.5f)
            {
                lastScan = Time.realtimeSinceStartup;
                cached = Scan();
            }
            if (cached == null)
            {
                GUILayout.Label("Нет корабля в редакторе.");
                return;
            }

            scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(320));
            foreach (string line in cached.Lines)
                GUILayout.Label(line);
            GUILayout.EndScrollView();
        }

        private static Assessment.Result Scan()
        {
            Ship ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
            if (ship == null || ship.Parts == null) return null;
            var snap = Assessment.Gather(ship.Parts);
            CelestialBody body = null;
            try { body = FlightGlobals.getHomeBody(); } catch { body = null; }
            return Assessment.Evaluate(snap, body, 80000, 0);
        }
    }
}
