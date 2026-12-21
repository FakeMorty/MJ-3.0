using System;
using HarmonyLib;
using MuMech;
using UnityEngine;

namespace MJAircraftApproach
{
    // Geometry and rules mirrored from tools/approach_sim.py, where they were
    // validated against 12 flight scenarios (straight-in, abeam, behind the
    // runway, wrong way, low, high, hill on the path, overhead crossing...).
    //
    // MechJeb 2.15.4.1 computes its approach "cone" from absolute positions
    // instead of the vessel's bearing, which makes the angle always ~180°:
    // the autopilot then flies to the initial approach point and circles it
    // forever, ignoring terrain ahead. This addon replaces the approach-phase
    // guidance with vessel-relative geometry and adds terrain/obstacle
    // clearance. Touchdown flare/rollout stay with MechJeb.
    internal static class Approach
    {
        // Waypoint geometry (metres along the runway direction from start;
        // negative = before the start threshold, on the approach side).
        internal const double FinalApproachOffset = 5000.0;  // FAP before touchdown (MechJeb constant)
        internal const double CaptureOffset = 2500.0;        // capture rail beyond the FAP
        internal const double TurnLineOffset = 1000.0;       // east of this: go around to the capture rail
        internal const double StraightInOffset = 500.0;      // enter final if this far west of the FAP
        internal const double NearFapDistance = 1000.0;      // or within this distance of the FAP
        internal const double SafetyOffset = 3000.0;         // lost-final safety: west of FAP-3000
        internal const double SafetyDistance = 1500.0;
        internal const double ConeAngle = 30.0;              // bearing to FAP for straight-in
        internal const double LostAngle = 60.0;
        internal const double TouchdownBearingTolerance = 3.0;
        internal const double TouchdownTimeThreshold = 5.0;   // seconds to the FAP
        internal const double FinalCrossTrack = 200.0;        // established on centreline east of FAP
        internal const double FinalVelAlign = 0.7;
        internal const double IapVelAlign = 0.5;

        // Sharper turns on our approach phases: MechJeb's airplane bank
        // default (30 deg) turns at ~4 deg/s (radius ~1130 m at 80 m/s);
        // 40 deg gives ~5.9 deg/s (radius ~780 m). The cap is raised only
        // while our phases run and the pilot's value is restored after;
        // MechJeb's own "roll limit" setting still wins if it is lower.
        internal const double ApproachBankAngle = 40.0;
        internal static bool BankOverridden;
        private static MechJebModuleAirplaneAutopilot bankOwner;
        private static double savedBank;

        internal static void SharpenBank(MechJebModuleSpaceplaneAutopilot ap)
        {
            MechJebModuleAirplaneAutopilot air = ap.Autopilot;
            if (air == null) return;
            if (!BankOverridden)
            {
                bankOwner = air;
                savedBank = air.BankAngle;
                BankOverridden = true;
            }
            if (air.BankAngle < ApproachBankAngle)
                air.BankAngle = ApproachBankAngle;
        }

        internal static void RestoreBank()
        {
            if (!BankOverridden) return;
            // Only put the old value back if nobody changed it meanwhile.
            if (bankOwner != null && Math.Abs(bankOwner.BankAngle - ApproachBankAngle) < 1e-6)
                bankOwner.BankAngle = savedBank;
            bankOwner = null;
            BankOverridden = false;
        }

        // Carrot (sliding target) guidance: a fixed point inside the turn
        // radius makes the aircraft orbit it; keep the lead well outside it.
        internal const double LeadMinimum = 2500.0;
        internal const double LeadPerCrossTrack = 1.73;       // 30° intercept
        internal const double RunOnLimit = 800.0;             // join the line no further than touchdown+800

        // Terrain / obstacle clearance.
        internal const double MarginFar = 60.0;
        internal const double MarginNear = 5.0;
        internal const double MarginPerMetre = 0.02;          // margin shrinks near the runway
        internal const double LookSeconds = 25.0;
        internal const double LookMinimum = 800.0;
        internal const double LookMaximum = 6000.0;
        internal const double ClimbCap = 12.0;                // m/s demanded climb
        internal const double VsMinimum = -15.0;
        internal const double VsMaximum = 12.0;
        private const int ClearanceSamples = 6;
        private static float lastScanTime = -100f;
        private static double lastDemand;

        internal struct Frame
        {
            internal Vector3d Up;
            internal Vector3d Dir;        // unit, horizontal, start -> end
            internal Vector3d Start;
            internal double Along;         // s: along-track from start
            internal double Cross;         // c: cross-track (sign irrelevant here)
            internal double FapS;
            internal double TouchdownS;
            internal double DistanceFap;
            internal double BearingError;  // 0° = FAP dead ahead along landing direction
            internal double VelAlign;      // +1 flying with the landing direction
            internal double Speed;
        }

        internal static bool TryFrame(MechJebModuleSpaceplaneAutopilot ap, out Frame f)
        {
            f = default;
            if (ap.runway.body == null) return false;

            Vector3d up = ap.runway.Up();
            Vector3d start = ap.runway.Start();
            Vector3d end = ap.runway.End();
            Vector3d dir = (end - start).ProjectOnPlane(up);
            if (dir.magnitude < 1e-6) return false;
            dir.Normalize();

            VesselState vs = ap.VesselState;
            Vector3d rel = vs.CoM - start;
            double s = Vector3d.Dot(rel, dir);
            double c = Vector3d.Dot(rel, Vector3d.Cross(up, dir));

            double fapS = ap.runway.touchdownPoint - FinalApproachOffset;
            Vector3d fap = PointOnLine(ap, start, dir, up, fapS);
            Vector3d df = (fap - vs.CoM).ProjectOnPlane(up);
            double dist = df.magnitude;

            Vector3d vel = vs.surfaceVelocity.ProjectOnPlane(up);
            double speed = vs.speedSurfaceHorizontal.Value;
            double velAlign = 1.0;
            if (vel.magnitude > 1.0 && speed > 1.0)
                velAlign = Vector3d.Dot(vel.normalized, dir);

            f = new Frame
            {
                Up = up,
                Dir = dir,
                Start = start,
                Along = s,
                Cross = c,
                FapS = fapS,
                TouchdownS = ap.runway.touchdownPoint,
                DistanceFap = dist,
                BearingError = dist < 1e-3 ? 0.0 : Vector3d.Angle(dir, df),
                VelAlign = velAlign,
                Speed = Math.Max(speed, 1.0),
            };
            return true;
        }

        // A point on the extended centreline at along-track s, at glideslope
        // altitude (never below the runway).
        internal static Vector3d PointOnLine(MechJebModuleSpaceplaneAutopilot ap,
            Vector3d start, Vector3d dir, Vector3d up, double s)
        {
            Vector3d p = start + s * dir;
            ap.runway.body.GetLatLonAlt(p, out double lat, out double lon, out _);
            double alt = ap.runway.start.altitude +
                         Math.Tan(ap.glideslope * Mathf.Deg2Rad) *
                         Math.Max(ap.runway.touchdownPoint - s, 0.0);
            return ap.runway.body.GetWorldSurfacePosition(lat, lon, alt);
        }

        // Never capture the final while flying away from the runway
        // (VelAlign <= 0): at a sharp turn rate a wrong-way capture forces
        // a 180 degree turn at the FAP itself and the aircraft flares off
        // the centreline. Mirrored in tools/approach_sim.py.
        internal static bool StraightIn(in Frame f) =>
            ((f.BearingError < ConeAngle && f.Along < f.FapS + StraightInOffset) ||
             f.DistanceFap < NearFapDistance) &&
            f.VelAlign > 0.0;

        // One evaluation of the approach state machine; returns the target
        // vector for the approach phases, or null when MechJeb should run
        // (flare / rollout) or on failure.
        private static bool MechJebOwns(MechJebModuleSpaceplaneAutopilot.AutolandApproachState state) =>
            state == MechJebModuleSpaceplaneAutopilot.AutolandApproachState.WAITINGFORFLARE ||
            state == MechJebModuleSpaceplaneAutopilot.AutolandApproachState.FLARE ||
            state == MechJebModuleSpaceplaneAutopilot.AutolandApproachState.ROLLOUT;

        internal static bool Step(MechJebModuleSpaceplaneAutopilot ap, out Vector3d target)
        {
            target = default;

            // Flare and rollout stay with MechJeb (its transitions live inside
            // the original method, so it must run for those states).
            if (MechJebOwns(ap.approachState)) return false;
            if (!TryFrame(ap, out Frame f)) return false;

            var state = ap.approachState;
            bool straightIn = StraightIn(f);

            // --- transitions ---
            if (state == MechJebModuleSpaceplaneAutopilot.AutolandApproachState.START ||
                state == MechJebModuleSpaceplaneAutopilot.AutolandApproachState.GLIDESLOPEINTERCEPT)
            {
                state = straightIn
                    ? MechJebModuleSpaceplaneAutopilot.AutolandApproachState.FAP
                    : MechJebModuleSpaceplaneAutopilot.AutolandApproachState.IAP;
            }
            if (state == MechJebModuleSpaceplaneAutopilot.AutolandApproachState.IAP && straightIn)
                state = MechJebModuleSpaceplaneAutopilot.AutolandApproachState.FAP;
            if (state == MechJebModuleSpaceplaneAutopilot.AutolandApproachState.FAP)
            {
                if (f.BearingError > LostAngle &&
                    f.Along < f.FapS - SafetyOffset &&
                    f.DistanceFap > SafetyDistance)
                {
                    state = MechJebModuleSpaceplaneAutopilot.AutolandApproachState.IAP;
                }
                else if (f.BearingError < TouchdownBearingTolerance &&
                         f.DistanceFap / f.Speed < TouchdownTimeThreshold)
                {
                    state = MechJebModuleSpaceplaneAutopilot.AutolandApproachState.TOUCHDOWN;
                }
                else if (f.Along > f.FapS &&
                         Math.Abs(f.Cross) < FinalCrossTrack &&
                         f.VelAlign > FinalVelAlign)
                {
                    state = MechJebModuleSpaceplaneAutopilot.AutolandApproachState.TOUCHDOWN;
                }
            }
            if (state == MechJebModuleSpaceplaneAutopilot.AutolandApproachState.TOUCHDOWN &&
                ap.VesselState.altitudeASL.Value < ap.runway.start.altitude + 25.0)
            {
                state = MechJebModuleSpaceplaneAutopilot.AutolandApproachState.WAITINGFORFLARE;
            }

            ap.approachState = state;

            // The touchdown-to-flare transition may have just handed the
            // remaining phases back to MechJeb.
            if (MechJebOwns(state)) return false;

            // --- targets ---
            double captureS = f.FapS - CaptureOffset;
            if (state == MechJebModuleSpaceplaneAutopilot.AutolandApproachState.START ||
                state == MechJebModuleSpaceplaneAutopilot.AutolandApproachState.IAP ||
                state == MechJebModuleSpaceplaneAutopilot.AutolandApproachState.GLIDESLOPEINTERCEPT)
            {
                double s;
                if (f.Along > f.FapS - TurnLineOffset)
                    s = captureS;                       // wrong side: go around to the capture rail
                else if (f.VelAlign < IapVelAlign)
                    s = f.FapS;                         // flying the wrong way: turn toward the final
                else
                    s = Math.Min(Math.Max(f.Along + LeadPerCrossTrack * Math.Abs(f.Cross), captureS), f.FapS);
                target = PointOnLine(ap, f.Start, f.Dir, f.Up, s);
                return true;
            }

            // FAP and touchdown: sliding target on the centreline ahead.
            double ahead = Math.Max(LeadPerCrossTrack * Math.Abs(f.Cross), LeadMinimum);
            double carrotS = f.Along + ahead;
            if (carrotS > f.TouchdownS + RunOnLimit && f.Along < f.TouchdownS + RunOnLimit)
                carrotS = f.TouchdownS + RunOnLimit;
            target = PointOnLine(ap, f.Start, f.Dir, f.Up, carrotS);
            return true;
        }

        // Climb rate needed to pass every point ahead with clearance, or 0.
        internal static double ClearanceDemand(MechJebModuleSpaceplaneAutopilot ap)
        {
            // Throttle: Drive can call the patched methods several times per frame.
            if (Time.realtimeSinceStartup - lastScanTime < 0.1f) return lastDemand;
            lastScanTime = Time.realtimeSinceStartup;
            lastDemand = 0;
            try
            {
                VesselState vs = ap.VesselState;
                CelestialBody body = ap.runway.body;
                double alt = vs.altitudeASL.Value;
                double speed = Math.Max(vs.speedSurfaceHorizontal.Value, 1.0);

                Vector3d up = ap.runway.Up();
                Vector3d vel = vs.surfaceVelocity.ProjectOnPlane(up);
                if (vel.magnitude < 1.0) return 0;
                Vector3d velHat = vel.normalized;

                double look = Math.Min(Math.Max(speed * LookSeconds, LookMinimum), LookMaximum);
                double marginNow = MarginAt(ap, up);

                for (int i = 1; i <= ClearanceSamples; i++)
                {
                    double d = look * i / ClearanceSamples;
                    Vector3d p = vs.CoM + velHat * d;
                    double needed = body.TerrainAltitude(p) + marginNow - alt;
                    if (needed > 0)
                    {
                        double rate = needed / Math.Max(d / speed, 1.0);
                        if (rate > lastDemand) lastDemand = rate;
                    }
                }

                // Buildings and other colliders (KSC towers, VAB...) have no
                // heightmap entry; a ray along the flight path finds them.
                if (Physics.Raycast((Vector3)vs.CoM, (Vector3)velHat, out RaycastHit hit, (float)look))
                {
                    body.GetLatLonAlt((Vector3d)hit.point, out _, out _, out double hitAlt);
                    double needed = hitAlt + marginNow - alt;
                    if (needed > 0)
                    {
                        double rate = needed / Math.Max(hit.distance / speed, 1.0);
                        if (rate > lastDemand) lastDemand = rate;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MJAircraftApproach] clearance scan failed: " + e.Message);
                lastDemand = 0;
            }
            return lastDemand;
        }

        private static Vector3d DirOf(MechJebModuleSpaceplaneAutopilot ap, Vector3d up)
        {
            Vector3d dir = (ap.runway.End() - ap.runway.Start()).ProjectOnPlane(up);
            dir.Normalize();
            return dir;
        }

        private static double MarginAt(MechJebModuleSpaceplaneAutopilot ap, Vector3d up)
        {
            double along = Vector3d.Dot(ap.VesselState.CoM - ap.runway.Start(), DirOf(ap, up));
            double dTd = ap.runway.touchdownPoint - along;
            return Math.Min(Math.Max(MarginPerMetre * dTd, MarginNear), MarginFar);
        }
    }

    [HarmonyPatch(typeof(MechJebModuleSpaceplaneAutopilot),
        nameof(MechJebModuleSpaceplaneAutopilot.GetAutolandTargetVector))]
    internal static class TargetVectorPatch
    {
        private static bool Prefix(MechJebModuleSpaceplaneAutopilot __instance, ref Vector3d __result)
        {
            try
            {
                if (__instance.runway.body == null) return true;

                // An approach speed above 150 m/s makes the turn radius tens
                // of kilometres wide - the aircraft then circles the field
                // instead of turning in. Reset to the stock default once.
                if (__instance.approachSpeed > 150.0)
                {
                    double bad = __instance.approachSpeed;
                    __instance.approachSpeed.Val = 80.0;
                    ScreenMessages.PostScreenMessage(
                        string.Format("MJ: скорость захода {0:F0} м/с нереалистична — исправлено на 80 м/с", bad),
                        6f, ScreenMessageStyle.UPPER_CENTER);
                }

                if (Approach.Step(__instance, out Vector3d target))
                {
                    Approach.SharpenBank(__instance); // tighter turns on our phases
                    // Refresh the descent target ourselves as well: it must be
                    // the clamped value for this same target (our Postfix on
                    // GetAutolandTargetVerticalSpeed), so the aircraft holds
                    // its glide path even if a Drive loop skips the stock call.
                    __instance.Autopilot.VertSpeedTarget =
                        __instance.GetAutolandTargetVerticalSpeed(target);
                    __result = target;
                    return false; // skip MechJeb's broken approach geometry
                }
                Approach.RestoreBank(); // flare / rollout: stock bank settings
                return true;            // MechJeb's own logic
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MJAircraftApproach] guidance failed, using stock logic: " + e.Message);
                Approach.RestoreBank();
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(MechJebModuleSpaceplaneAutopilot),
        nameof(MechJebModuleSpaceplaneAutopilot.GetAutolandTargetHeading))]
    internal static class TargetHeadingPatch
    {
        // MechJeb feeds a world position into its alignment formula, which
        // turns the alignment error into numerical noise and kicks the heading
        // target around on final. Steer at the target itself; the sliding
        // centreline target already includes the intercept lead.
        private static bool Prefix(MechJebModuleSpaceplaneAutopilot __instance,
            Vector3d vectorToWaypoint, ref double __result)
        {
            try
            {
                if (__instance.runway.body == null) return true;
                __result = __instance.VesselState.HeadingFromDirection(vectorToWaypoint);
                return false;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MJAircraftApproach] heading failed, using stock logic: " + e.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(MechJebModuleSpaceplaneAutopilot),
        nameof(MechJebModuleSpaceplaneAutopilot.GetAutolandTargetVerticalSpeed))]
    internal static class TargetVerticalSpeedPatch
    {
        private static void Postfix(MechJebModuleSpaceplaneAutopilot __instance, ref double __result)
        {
            try
            {
                if (__instance.runway.body == null) return;
                double vs = Math.Min(Math.Max(__result, Approach.VsMinimum), Approach.VsMaximum);

                var state = __instance.approachState;
                if (state != MechJebModuleSpaceplaneAutopilot.AutolandApproachState.WAITINGFORFLARE &&
                    state != MechJebModuleSpaceplaneAutopilot.AutolandApproachState.FLARE &&
                    state != MechJebModuleSpaceplaneAutopilot.AutolandApproachState.ROLLOUT)
                {
                    double demand = Approach.ClearanceDemand(__instance);
                    if (demand > 0)
                        vs = Math.Max(vs, Math.Min(demand, Approach.ClimbCap));
                }
                __result = vs;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MJAircraftApproach] vertical speed clamp failed: " + e.Message);
            }
        }
    }

    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public sealed class ApproachAddon : MonoBehaviour
    {
        private const string HarmonyId = "unofficial.mjaircraftapproach.guidance";
        private Harmony harmony;

        private void Start()
        {
            try
            {
                harmony = new Harmony(HarmonyId);
                harmony.PatchAll(typeof(ApproachAddon).Assembly);
            }
            catch (Exception e)
            {
                Debug.LogError("[MJAircraftApproach] Harmony patch failed: " + e);
                if (harmony != null) harmony.UnpatchAll(HarmonyId);
                harmony = null;
            }
        }

        private void LateUpdate()
        {
            // If autoland was disengaged mid-approach, Drive stops calling
            // the target patch; put the pilot's bank setting back here.
            if (!Approach.BankOverridden) return;
            Vessel v = FlightGlobals.ActiveVessel;
            MechJebCore core = v == null ? null : v.GetMasterMechJeb();
            var sp = core == null ? null : core.GetComputerModule<MechJebModuleSpaceplaneAutopilot>();
            if (sp == null || !sp.Enabled) Approach.RestoreBank();
        }

        private void OnDestroy()
        {
            Approach.RestoreBank();
            if (harmony != null) harmony.UnpatchAll(HarmonyId);
        }
    }
}
