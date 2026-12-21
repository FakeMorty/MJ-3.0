using System;
using System.Collections.Generic;
using System.Globalization;
using MuMech;
using UnityEngine;

namespace MJSSTO
{
    // SSTO autopilot: takeoff roll, climb, engine-mode switch, rocket
    // ascent and circularisation. Attitude is delegated to MechJeb's
    // attitude controller; throttle and phase logic are our own. The
    // constants below are mirrored in tools/ssto_sim.py, where the
    // profile was validated before being embedded here.
    //
    // Version 1 targets altitude + inclination only. RAAN is NOT
    // controlled (stated in the UI).
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public sealed class PilotWindow : MonoBehaviour
    {
        private enum Phase { Off, Roll, Climb, Switching, Rocket, Coast, Circularize }

        // --- guidance constants (validated by tools/ssto_sim.py) ---
        private const double RotateSpeed = 60.0;          // m/s, rotate decision
        private const double RollTimeout = 150.0;         // s without reaching rotate speed
        private const double RollRunwayLimit = 2500.0;    // m of runway before giving up
        private const double ClimbLiftoffTimeout = 60.0;  // s in climb with wheels still down
        private const double GearUpAgl = 300.0;           // m, retract gear
        private const double LevelOffStart = 15000.0;     // m, start easing pitch 10° -> 2°
        private const double LevelOffEnd = 20000.0;       // m, level pitch reached
        private const double SwitchAltitude = 20000.0;    // m, minimum altitude for mode switch
        private const double SwitchSpeed = 550.0;         // m/s, jets may switch at this speed
        private const double SwitchMaxSpeed = 1100.0;     // m/s, force switch (jets saturated)
        private const double StarveAltitude = 12000.0;    // m, intake starvation may force switch
        private const double TurnRate = 1.5;              // deg/s heading slew
        private const double PitchRate = 3.0;             // deg/s pitch slew
        private const double RocketPitchLead = 2.0;       // deg above velocity vector
        private const double ApCutMargin = 2000.0;        // m above target: cut engines
        private const double CircularizeGap = 10000.0;    // m altitude gap to apoapsis
        private const double CircularizeGamma = 2.0;      // deg, |flight path angle| to circularise
        private const double ApLostMargin = 5000.0;       // m: apoapsis fell too low
        private const double PeDoneMargin = 500.0;        // m: periapsis within target-500 -> done
        private const double CircularizeMaxBurn = 400.0;  // s
        private const double SwitchSettle = 2.0;          // s to confirm rocket engines
        private const double CoastTimeout = 900.0;        // s waiting for apoapsis
        private const double MinAgl = 1.5;                // m, wheels off the ground

        private Rect window = new Rect(430, 130, 470, 470);
        private bool visible = true;
        private Vector2 scroll;
        private Phase phase = Phase.Off;
        private string status = "Автопилот выключен. Оценка ниже — только чтение.";
        private string altText = "80";
        private string incText = "0";
        private double targetAltM = 80000;
        private double targetIncDeg;
        private double azimuth;
        private string azNote = "";
        private double headingCurrent;
        private double pitchCurrent;
        private double phaseStart;
        private double rollDistance;
        private bool gearUpDone;
        private readonly List<ModuleEngines> jetEngines = new List<ModuleEngines>();
        private readonly List<ModuleEngines> rocketEngines = new List<ModuleEngines>();
        private readonly List<MultiModeEngine> multiModes = new List<MultiModeEngine>();
        private Assessment.Result lastEval;
        private float lastEvalTime = -10f;

        // Shared with MechJebModuleSSTO: when MechJeb is on the vessel, the
        // panel is drawn as a native MechJeb window and this addon only flies.
        internal static PilotWindow Instance;

        private void Awake()
        {
            Instance = this;
        }

        // True when the MechJeb-integrated window owns the UI (module exists
        // on the vessel's MechJeb); the standalone window then stands down.
        private static bool MechJebShowsWindow()
        {
            try
            {
                Vessel v = FlightGlobals.ActiveVessel;
                MechJebCore core = v == null ? null : v.GetMasterMechJeb();
                return core != null && core.GetComputerModule<MechJebModuleSSTO>() != null;
            }
            catch
            {
                return false;
            }
        }

        private void OnGUI()
        {
            if (MechJebShowsWindow()) return;
            if (GUI.Button(new Rect(430, 65, 190, 25), "MJ SSTO — автопилот")) visible = !visible;
            if (!visible) return;
            window = GUILayout.Window(724697, window, DrawWindow, "SSTO: оценка и автопилот");
        }

        private void DrawWindow(int id)
        {
            try { Draw(); }
            catch (Exception e) { GUILayout.Label("Ошибка окна: " + e.Message); }
            GUI.DragWindow();
        }

        internal void Draw()
        {
            GUILayout.Label("Цель (версия 1): высота и наклонение. RAAN не регулируется.");
            GUILayout.BeginHorizontal();
            GUILayout.Label("Высота, км:", GUILayout.Width(90));
            altText = GUILayout.TextField(altText, GUILayout.Width(60));
            GUILayout.Label("Наклонение, °:", GUILayout.Width(100));
            incText = GUILayout.TextField(incText, GUILayout.Width(60));
            GUILayout.EndHorizontal();

            RefreshTargetsSilently();

            GUILayout.Space(3);
            GUILayout.Label("Оценка возможностей (до включения автопилота):");

            if (lastEval == null || Time.realtimeSinceStartup - lastEvalTime > 0.5f)
            {
                lastEvalTime = Time.realtimeSinceStartup;
                Vessel v = FlightGlobals.ActiveVessel;
                lastEval = v == null ? null : Assessment.Evaluate(Assessment.Gather(v.Parts), v.mainBody, targetAltM, targetIncDeg);
            }
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(240));
            if (lastEval == null) GUILayout.Label("Нет активного аппарата.");
            else foreach (string line in lastEval.Lines) GUILayout.Label(line);
            GUILayout.EndScrollView();

            GUILayout.Space(3);
            if (phase == Phase.Off)
            {
                if (GUILayout.Button("Начать разбег с полосы")) StartFlight();
            }
            else
            {
                if (GUILayout.Button("Остановить автопилот")) StopFlight("остановлено пользователем");
            }
            GUILayout.Label("Статус: " + status);
        }

        // Keep the displayed assessment in sync with the fields being typed;
        // invalid input simply keeps the previous target.
        private void RefreshTargetsSilently()
        {
            double a;
            double i;
            bool okA = double.TryParse(altText, NumberStyles.Float, CultureInfo.InvariantCulture, out a) ||
                       double.TryParse(altText, NumberStyles.Float, CultureInfo.CurrentCulture, out a);
            bool okI = double.TryParse(incText, NumberStyles.Float, CultureInfo.InvariantCulture, out i) ||
                       double.TryParse(incText, NumberStyles.Float, CultureInfo.CurrentCulture, out i);
            if (okA && a >= 14 && a <= 500) targetAltM = a * 1000.0;
            if (okI && i >= -180 && i <= 180) targetIncDeg = i;
        }

        private bool ParseTargets()
        {
            double a;
            if (!double.TryParse(altText, NumberStyles.Float, CultureInfo.InvariantCulture, out a) &&
                !double.TryParse(altText, NumberStyles.Float, CultureInfo.CurrentCulture, out a))
            {
                status = "Высота: введите число (например 80).";
                return false;
            }
            double i;
            if (!double.TryParse(incText, NumberStyles.Float, CultureInfo.InvariantCulture, out i) &&
                !double.TryParse(incText, NumberStyles.Float, CultureInfo.CurrentCulture, out i))
            {
                status = "Наклонение: введите число (например 0).";
                return false;
            }
            if (a < 14 || a > 500) { status = "Высота орбиты: от 14 до 500 км."; return false; }
            if (i < -180 || i > 180) { status = "Наклонение: от -180 до 180."; return false; }
            targetAltM = a * 1000.0;
            targetIncDeg = i;
            return true;
        }

        // Launch azimuth from cos(i) = cos(lat) * sin(az); unreachable
        // inclinations fall back to due east with an explicit note.
        private static double LaunchAzimuth(double incDeg, double latDeg, out string note)
        {
            double lat = latDeg * Mathf.Deg2Rad;
            double inc = Math.Abs(incDeg) * Mathf.Deg2Rad;
            double sinAz = Math.Cos(inc) / Math.Max(Math.Cos(lat), 1e-6);
            note = "";
            if (sinAz > 1.0)
            {
                sinAz = 1.0;
                note = string.Format("наклонение {0:F0}° недостижимо с широты {1:F0}° — будет ≈ {1:F0}° (восток)",
                    Math.Abs(incDeg), Math.Abs(latDeg));
            }
            else if (sinAz < -1.0)
            {
                sinAz = -1.0;
                note = "наклонение недостижимо с этой широты — будет крайнее значение";
            }
            double az = Math.Asin(sinAz) * Mathf.Rad2Deg;
            if (incDeg < 0) az = (360.0 - az) % 360.0; // mirror for southbound
            return az;
        }

        private static double CurrentHeading(Vessel v)
        {
            Vector3d fwd = v.GetTransform().forward;
            Vector3d up = v.transform.up;
            // Геометрический север/восток — по образцу stock Vessel,
            // но без зависимости от скорости (на полосе она ≈ 0).
            Vector3d north = Vector3d.Exclude(up, v.mainBody.transform.up);
            if (north.sqrMagnitude < 1e-12)
                north = Vector3d.Exclude(up, v.mainBody.transform.forward);
            north = north.normalized;
            Vector3d east = Vector3d.Cross(v.mainBody.angularVelocity, up);
            if (east.sqrMagnitude < 1e-12)
                east = Vector3d.Cross(up, north);
            east = east.normalized;
            double h = Math.Atan2(Vector3d.Dot(fwd, east), Vector3d.Dot(fwd, north)) * Mathf.Rad2Deg;
            if (h < 0) h += 360.0;
            return h;
        }

        private static double Slew(double cur, double target, double maxStep)
        {
            double d = target - cur;
            while (d > 180) d -= 360;
            while (d < -180) d += 360;
            return cur + Math.Max(-maxStep, Math.Min(maxStep, d));
        }

        private void CollectEngines()
        {
            jetEngines.Clear();
            rocketEngines.Clear();
            multiModes.Clear();
            foreach (Part p in FlightGlobals.ActiveVessel.Parts)
            {
                for (int m = 0; m < p.Modules.Count; m++)
                {
                    PartModule pm = p.Modules[m];
                    var mm = pm as MultiModeEngine;
                    if (mm != null) multiModes.Add(mm);
                    var e = pm as ModuleEngines;
                    if (e == null || e.propellants == null) continue;
                    bool air = false, solid = false, lf = false;
                    foreach (Propellant pr in e.propellants)
                    {
                        if (pr == null) continue;
                        if (pr.name == "IntakeAir") air = true;
                        else if (pr.name == "SolidFuel") solid = true;
                        else if (pr.name == "LiquidFuel") lf = true;
                    }
                    if (solid) continue;
                    if (air) jetEngines.Add(e);
                    else if (lf) rocketEngines.Add(e);
                }
            }
        }

        private static bool EngineHasAir(ModuleEngines e)
        {
            if (e == null || e.propellants == null) return false;
            foreach (Propellant pr in e.propellants)
                if (pr != null && pr.name == "IntakeAir") return true;
            return false;
        }

        private bool PartHasMultiMode(Part p)
        {
            if (p == null) return false;
            for (int m = 0; m < p.Modules.Count; m++)
                if (p.Modules[m] is MultiModeEngine) return true;
            return false;
        }

        private void EnsureAirModeAndIgnite()
        {
            foreach (var mm in multiModes)
            {
                bool primaryIsAir = EngineHasAir(mm.PrimaryEngine);
                if (mm.runningPrimary != primaryIsAir) mm.ToggleMode(); // want air mode for takeoff
            }
            foreach (var e in jetEngines) e.Activate();
        }

        private void DoSwitch()
        {
            foreach (var mm in multiModes)
            {
                bool primaryIsAir = EngineHasAir(mm.PrimaryEngine);
                if (mm.runningPrimary == primaryIsAir) mm.ToggleMode(); // air -> rocket
            }
            foreach (var e in jetEngines)
                if (!PartHasMultiMode(e.part)) e.Shutdown();
            foreach (var e in rocketEngines)
                if (!PartHasMultiMode(e.part)) e.Activate();
        }

        private bool AnyRocketRunning()
        {
            foreach (var e in rocketEngines)
                if (e.isOperational) return true;
            return false;
        }

        private bool AnyJetRunning()
        {
            foreach (var e in jetEngines)
                if (e.isOperational) return true;
            return false;
        }

        private void Throttle(float t)
        {
            Vessel v = FlightGlobals.ActiveVessel;
            if (v != null) v.ctrlState.mainThrottle = t;
        }

        private void SteerHeading(double h, double p, double roll)
        {
            if (core == null) return;
            core.Attitude.Enabled = true;
            core.Attitude.attitudeTo(h, p, roll, core, fixCOT: true);
        }

        private void SteerPrograde()
        {
            if (core == null) return;
            Vector3d vel = vessel.orbit.GetVel();
            if (vel.magnitude < 1.0) return;
            core.Attitude.Enabled = true;
            core.Attitude.attitudeTo(vel.normalized, AttitudeReference.INERTIAL_COT, core);
        }

        private MechJebCore core;
        private Vessel vessel;

        private void StartFlight()
        {
            vessel = FlightGlobals.ActiveVessel;
            if (vessel == null) { status = "Нет активного аппарата."; return; }
            if (!vessel.LandedOrSplashed) { status = "Нужен аппарат на полосе (на земле)."; return; }
            core = vessel.GetMasterMechJeb();
            if (core == null) { status = "MechJeb не найден на аппарате."; return; }
            if (!ParseTargets()) return;

            var eval = Assessment.Evaluate(Assessment.Gather(vessel.Parts), vessel.mainBody, targetAltM, targetIncDeg);
            if (!eval.CanStart)
            {
                status = "Старт заблокирован: " + eval.BlockReason;
                return;
            }

            azimuth = LaunchAzimuth(targetIncDeg, vessel.latitude, out azNote);
            headingCurrent = CurrentHeading(vessel);
            pitchCurrent = 0;
            gearUpDone = false;
            rollDistance = 0;

            CollectEngines();
            if (jetEngines.Count == 0) { status = "Нет реактивных двигателей."; return; }
            if (rocketEngines.Count == 0) { status = "Нет ракетных двигателей."; return; }
            EnsureAirModeAndIgnite();

            vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes, false);
            vessel.ActionGroups.SetGroup(KSPActionGroup.SAS, false);
            core.Attitude.Enabled = true;

            phaseStart = Planetarium.GetUniversalTime();
            phase = Phase.Roll;
            status = "Разбег по полосе..." + (azNote.Length > 0 ? " ⚠ " + azNote : "");
        }

        private void StopFlight(string why)
        {
            Throttle(0);
            if (core != null) core.Attitude.attitudeDeactivate();
            phase = Phase.Off;
            status = why;
            Debug.Log("[MJSSTO] " + why);
        }

        private void Fail(string why) => StopFlight("Остановлено: " + why);

        private double Agl(VesselState vs)
        {
            return vs.altitudeASL.Value - FlightGlobals.ActiveVessel.mainBody.TerrainAltitude(vs.CoM);
        }

        private void FixedUpdate()
        {
            if (phase == Phase.Off) return;
            try { Step(); }
            catch (Exception e) { Fail("исключение: " + e.Message); }
        }

        private void Step()
        {
            vessel = FlightGlobals.ActiveVessel;
            if (vessel == null) { Fail("нет активного аппарата"); return; }
            core = vessel.GetMasterMechJeb();
            if (core == null) { Fail("MechJeb недоступен"); return; }

            VesselState vs = core.VesselState;
            double ut = Planetarium.GetUniversalTime();
            double dt = Time.fixedDeltaTime;
            double alt = vs.altitudeASL.Value;
            double agl = Agl(vs);
            double speed = vs.speedSurfaceHorizontal.Value;
            double apA = vessel.orbit.ApA;
            double peA = vessel.orbit.PeA;

            switch (phase)
            {
                case Phase.Roll:
                {
                    Throttle(1);
                    SteerHeading(headingCurrent, 0, 0);
                    rollDistance += speed * dt;
                    if (speed >= RotateSpeed && agl > MinAgl * 0.5)
                    {
                        phase = Phase.Climb;
                        pitchCurrent = 10;
                        status = "Отрыв и набор высоты...";
                        phaseStart = ut;
                    }
                    else if (ut - phaseStart > 10 && !AnyJetRunning())
                    {
                        Fail("реактивные двигатели не запустились");
                    }
                    else if (ut - phaseStart > RollTimeout && speed < RotateSpeed * 0.9)
                    {
                        Fail("разбег слишком медленный — не набирает скорость взлёта");
                    }
                    else if (rollDistance > RollRunwayLimit && agl < MinAgl)
                    {
                        Fail("не отрывился за " + RollRunwayLimit.ToString("F0") +
                             " м разбега — проверьте тягу и площадь крыла");
                    }
                    break;
                }

                case Phase.Climb:
                {
                    headingCurrent = Slew(headingCurrent, azimuth, TurnRate * dt);
                    double pitchTarget;
                    if (alt < LevelOffStart) pitchTarget = 10;
                    else if (alt >= LevelOffEnd) pitchTarget = 2;
                    else pitchTarget = 10 + (2 - 10) * (alt - LevelOffStart) / (LevelOffEnd - LevelOffStart);
                    pitchCurrent = Slew(pitchCurrent, pitchTarget, PitchRate * dt);
                    SteerHeading(headingCurrent, pitchCurrent, 0);
                    Throttle(1);

                    if (!gearUpDone && agl > GearUpAgl)
                    {
                        vessel.ActionGroups.SetGroup(KSPActionGroup.Gear, false);
                        gearUpDone = true;
                    }

                    bool starving = vs.intakeAir < vs.intakeAirNeeded && alt > StarveAltitude && speed > 100;
                    if ((alt >= SwitchAltitude && speed >= SwitchSpeed) || speed >= SwitchMaxSpeed || starving)
                    {
                        DoSwitch();
                        phase = Phase.Switching;
                        phaseStart = ut;
                        status = "Переключение на ракетный режим..." + (starving ? " (воздух кончился)" : "");
                    }
                    else if (vs.speedVertical.Value < -30 && agl < 1000)
                    {
                        Fail("пикирование на наборе");
                    }
                    else if (agl < MinAgl && ut - phaseStart > ClimbLiftoffTimeout)
                    {
                        Fail("не отрывается — мало площади крыла или тяги");
                    }
                    break;
                }

                case Phase.Switching:
                {
                    SteerHeading(headingCurrent, Math.Max(pitchCurrent, 3), 0);
                    Throttle(1);
                    if (ut - phaseStart >= SwitchSettle)
                    {
                        if (!AnyRocketRunning())
                        {
                            Fail("ракетные двигатели не запустились после переключения");
                            return;
                        }
                        phase = Phase.Rocket;
                        phaseStart = ut;
                        status = "Ракетный участок: набор до апогея " + (targetAltM / 1000).ToString("F0") + " км...";
                    }
                    break;
                }

                case Phase.Rocket:
                {
                    double speedTotal = Math.Max(vs.speedSurface.Value, 1.0);
                    double gamma = Math.Asin(Math.Max(-1, Math.Min(1, vs.speedVertical.Value / speedTotal))) * Mathf.Rad2Deg;
                    double pitchTarget = Math.Max(gamma + RocketPitchLead, 0);
                    headingCurrent = Slew(headingCurrent, azimuth, TurnRate * dt);
                    pitchCurrent = Slew(pitchCurrent, pitchTarget, PitchRate * dt);
                    SteerHeading(headingCurrent, pitchCurrent, 0);
                    Throttle(1);

                    if (!AnyRocketRunning()) { Fail("топливо ракетного участка исчерпано"); return; }
                    if (apA >= targetAltM + ApCutMargin)
                    {
                        Throttle(0);
                        phase = Phase.Coast;
                        phaseStart = ut;
                        status = "Свободный полёт к апогею...";
                    }
                    break;
                }

                case Phase.Coast:
                {
                    SteerPrograde();
                    Throttle(0);
                    double gamma = Math.Abs(Math.Asin(Math.Max(-1, Math.Min(1,
                        vs.speedVertical.Value / Math.Max(vs.speedSurface.Value, 1.0)))) * Mathf.Rad2Deg);

                    if (apA < targetAltM - ApLostMargin)
                    {
                        phase = Phase.Rocket;
                        phaseStart = ut;
                        status = "Апогей потерялся — повторный набор...";
                    }
                    else if (apA >= targetAltM - ApLostMargin && apA - alt < CircularizeGap && gamma < CircularizeGamma)
                    {
                        phase = Phase.Circularize;
                        phaseStart = ut;
                        status = "Выход на круговую орбиту...";
                    }
                    else if (ut - phaseStart > CoastTimeout)
                    {
                        Fail("не добрался до апогея");
                    }
                    break;
                }

                case Phase.Circularize:
                {
                    SteerPrograde();
                    Throttle(1);
                    if (peA >= targetAltM - PeDoneMargin && apA >= targetAltM - ApLostMargin)
                    {
                        StopFlight(string.Format("Готово: апогей {0:F1} км, перигей {1:F1} км (цель {2:F0} км).",
                            apA / 1000.0, peA / 1000.0, targetAltM / 1000.0));
                        return;
                    }
                    if (apA < targetAltM - ApLostMargin)
                    {
                        phase = Phase.Rocket;
                        phaseStart = ut;
                        status = "Апогей просел во время коррекции — повторный набор...";
                    }
                    else if (!AnyRocketRunning())
                    {
                        Fail("топливо исчерпано до выхода на круговую орбиту");
                    }
                    else if (ut - phaseStart > CircularizeMaxBurn)
                    {
                        Fail("корректирующая тяга длилась дольше " + CircularizeMaxBurn.ToString("F0") + " с");
                    }
                    break;
                }
            }
        }

        private void OnDestroy()
        {
            Instance = null;
            if (phase != Phase.Off)
            {
                Throttle(0);
                if (core != null) core.Attitude.attitudeDeactivate();
                phase = Phase.Off;
            }
        }
    }
}
