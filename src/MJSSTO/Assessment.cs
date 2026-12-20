using System;
using System.Collections.Generic;

namespace MJSSTO
{
    // Read-only capability assessment shared by the editor panel and the
    // flight window. Every number is printed together with the formula and
    // the assumptions behind it; the verdict vocabulary is fixed:
    //   "вероятно хватит" / "погранично" / "вероятно не хватит" /
    //   "недостаточно данных" (+ "не применяется" when a section does not
    //   apply to this configuration).
    // The same formulas are mirrored in tools/ssto_sim.py, which validates
    // them against reference configurations and flies the ascent profile.
    internal static class Assessment
    {
        internal const double G0 = 9.80665;        // m/s^2
        internal const double RhoSeaLevel = 1.225; // kg/m^3
        internal const double ScaleHeight = 8500.0;  // m (exponential atmosphere assumption)

        // Assumed air-breathing leg profile (stated in the UI).
        internal const double ProfileSeconds = 180.0;  // s of jet flight before handover
        internal const double ProfileAltitude = 9000.0;  // m average altitude of that leg
        internal const double HandoverSpeed = 600.0;   // m/s velocity handed to the rocket phase

        // Assumed rocket-leg budget (stated in the UI).
        internal const double RocketLosses = 1300.0;   // m/s gravity + drag + steering losses

        // Verdict bands (stated in the UI together with their justification).
        internal const double RocketOkBand = 1.15;     // usable/needed >= 1.15 -> "вероятно хватит"
        internal const double RocketBorderBand = 1.0;      // 1.00 .. 1.15 -> "погранично"
        internal const double AirOkBand = 1.0;         // upper-bound burn method: >= 1.0 -> "вероятно хватит"
        internal const double AirBorderBand = 0.85;        // 0.85 .. 1.00 -> "погранично"

        internal const string OkText = "вероятно хватит";
        internal const string BorderText = "погранично";
        internal const string NoText = "вероятно не хватит";
        internal const string NoDataText = "недостаточно данных";
        internal const string NaText = "не применяется";

        internal sealed class EngineInfo
        {
            internal string Name = "";
            internal double ThrustSl;   // kN at current thrust limiter
            internal double IspSl;      // s
            internal double IspVac;     // s
            internal double LfRatio;    // volumetric propellant ratios
            internal double OxRatio;
            internal double AirRatio;
            internal bool UsesLf;
            internal bool UsesOx;
            internal bool UsesAir;
            internal bool UsesSolid;
            internal string OtherPropellant = "";
        }

        // What the panel scans: identical for editor ships and flight vessels
        // because both are lists of parts.
        internal sealed class Snapshot
        {
            internal double TotalMassT;
            internal double LfUnits;
            internal double OxUnits;
            internal double LfMassT;
            internal double OxMassT;
            internal double LfDensity = 0.005;   // t/unit, overwritten from definitions
            internal double OxDensity = 0.005;   // t/unit
            internal double AirDensity = 0.0005; // t/unit
            internal bool DensitiesKnown = true;
            internal readonly List<EngineInfo> Jets = new List<EngineInfo>();
            internal readonly List<EngineInfo> Rockets = new List<EngineInfo>();
            internal bool HasSolid;
            internal bool HasUnknown;
            internal string UnknownReason = "";
            internal double WingAreaM2;
            internal int WingParts;
            internal double IntakeAreaM2;
            internal int IntakeCount;
            internal string ScanNote = "";
        }

        internal sealed class Result
        {
            internal readonly List<string> Lines = new List<string>();
            internal string Overall = NoDataText;
            internal bool CanStart;
            internal string BlockReason = "";
        }

        private static string Title(Part p)
        {
            if (p == null) return "?";
            if (p.partInfo != null && !string.IsNullOrEmpty(p.partInfo.title)) return p.partInfo.title;
            return p.name;
        }

        private static PartResourceDefinition Def(string name)
        {
            try { return PartResourceLibrary.Instance.GetDefinition(name); }
            catch { return null; }
        }

        internal static Snapshot Gather(List<Part> parts)
        {
            var s = new Snapshot();
            if (parts == null)
            {
                s.ScanNote = "нет списка частей";
                return s;
            }

            PartResourceDefinition lfDef = Def("LiquidFuel");
            PartResourceDefinition oxDef = Def("Oxidizer");
            PartResourceDefinition airDef = Def("IntakeAir");
            if (lfDef == null || oxDef == null || airDef == null) s.DensitiesKnown = false;
            if (lfDef != null) s.LfDensity = lfDef.density;
            if (oxDef != null) s.OxDensity = oxDef.density;
            if (airDef != null) s.AirDensity = airDef.density;

            foreach (Part p in parts)
            {
                if (p == null) continue;
                s.TotalMassT += p.mass;
                foreach (PartResource r in p.Resources)
                {
                    if (r == null || r.info == null) continue;
                    s.TotalMassT += r.amount * r.info.density;
                    if (r.info.name == "LiquidFuel") { s.LfUnits += r.amount; s.LfMassT += r.amount * r.info.density; }
                    else if (r.info.name == "Oxidizer") { s.OxUnits += r.amount; s.OxMassT += r.amount * r.info.density; }
                }

                for (int m = 0; m < p.Modules.Count; m++)
                {
                    PartModule pm = p.Modules[m];
                    if (pm == null || !pm.isEnabled) continue;

                    var ls = pm as ModuleLiftingSurface;
                    if (ls != null)
                    {
                        double a = ls.deflectionLiftCoeff;
                        if (a > 0 && !double.IsNaN(a) && !double.IsInfinity(a))
                        {
                            s.WingAreaM2 += a;
                            s.WingParts++;
                        }
                        continue;
                    }

                    var intake = pm as ModuleResourceIntake;
                    if (intake != null)
                    {
                        if (intake.area > 0 && !double.IsNaN(intake.area))
                        {
                            s.IntakeAreaM2 += intake.area;
                            s.IntakeCount++;
                        }
                        continue;
                    }

                    var eng = pm as ModuleEngines;
                    if (eng == null || eng.propellants == null) continue;

                    var info = new EngineInfo { Name = Title(p) };
                    info.ThrustSl = eng.maxThrust * (eng.thrustPercentage * 0.01);
                    if (eng.atmosphereCurve != null)
                    {
                        info.IspSl = eng.atmosphereCurve.Evaluate(1f);
                        info.IspVac = eng.atmosphereCurve.Evaluate(0f);
                    }

                    foreach (Propellant pr in eng.propellants)
                    {
                        if (pr == null || string.IsNullOrEmpty(pr.name)) continue;
                        if (pr.name == "IntakeAir") { info.UsesAir = true; info.AirRatio = pr.ratio; }
                        else if (pr.name == "LiquidFuel") { info.UsesLf = true; info.LfRatio = pr.ratio; }
                        else if (pr.name == "Oxidizer") { info.UsesOx = true; info.OxRatio = pr.ratio; }
                        else if (pr.name == "SolidFuel") info.UsesSolid = true;
                        else if (string.IsNullOrEmpty(info.OtherPropellant)) info.OtherPropellant = pr.name;
                    }

                    if (info.ThrustSl <= 0) continue;

                    if (info.UsesSolid)
                    {
                        s.HasSolid = true;
                    }
                    else if (info.UsesAir)
                    {
                        s.Jets.Add(info);
                    }
                    else if (info.UsesLf && info.LfRatio > 0)
                    {
                        s.Rockets.Add(info);
                    }
                    else
                    {
                        s.HasUnknown = true;
                        string what = string.IsNullOrEmpty(info.OtherPropellant) ? "неизвестный ресурс" : info.OtherPropellant;
                        if (string.IsNullOrEmpty(s.UnknownReason)) s.UnknownReason = info.Name + " — " + what;
                    }
                }
            }
            return s;
        }

        private static double Rank(string v)
        {
            if (v == OkText) return 3;
            if (v == BorderText) return 2;
            if (v == NoText) return 1;
            return 0;
        }

        private static string Worst(string a, string b)
        {
            if (a == NaText) return b;
            if (b == NaText) return a;
            return Rank(a) <= Rank(b) ? a : b;
        }

        private static double WeightedIsp(List<EngineInfo> engines, bool vac)
        {
            double t = 0, ti = 0;
            foreach (var e in engines)
            {
                double isp = vac ? e.IspVac : e.IspSl;
                if (isp <= 0) continue;
                t += e.ThrustSl;
                ti += e.ThrustSl * isp;
            }
            return t > 0 ? ti / t : 0;
        }

        private static double SumThrust(List<EngineInfo> engines)
        {
            double t = 0;
            foreach (var e in engines) t += e.ThrustSl;
            return t;
        }

        // Thrust-weighted mass ratio OX/LF from volumetric propellant ratios.
        private static double OxMassPerLfMass(Snapshot s)
        {
            double t = 0, r = 0;
            foreach (var e in s.Rockets)
            {
                if (!e.UsesOx || e.LfRatio <= 0) continue;
                double rm = (e.OxRatio * s.OxDensity) / (e.LfRatio * s.LfDensity);
                t += e.ThrustSl;
                r += e.ThrustSl * rm;
            }
            return t > 0 ? r / t : 0;
        }

        internal static Result Evaluate(Snapshot s, CelestialBody body, double targetAltM, double targetIncDeg)
        {
            var r = new Result();

            r.Lines.Add(string.Format(
                "Масса: {0:F1} т · LiquidFuel: {1:F0} ед. ({2:F2} т) · окислитель: {3:F0} ед. ({4:F2} т)",
                s.TotalMassT, s.LfUnits, s.LfMassT, s.OxUnits, s.OxMassT));
            r.Lines.Add(string.Format(
                "Ракетных двигателей: {0} · воздушно-реактивных: {1} · воздухозаборников: {2} (площадь {3:F2} м²)",
                s.Rockets.Count, s.Jets.Count, s.IntakeCount, s.IntakeAreaM2));
            if (!s.DensitiesKnown)
                r.Lines.Add("⚠ не удалось получить плотности ресурсов — " + NoDataText + " (допущение: стандартные плотности KSP).");
            if (s.HasUnknown)
                r.Lines.Add("⚠ неподдерживаемые двигатели: " + s.UnknownReason + " — в расчёт не включены (учитываются только LiquidFuel/окислитель).");
            if (s.HasSolid)
                r.Lines.Add("⚠ есть твердотопливные двигатели — конфигурация не является чистым SSTO, автоматика ими не управляет.");

            // ---------- air-breathing leg ----------
            string airVerdict = NaText;
            double airBurnT = 0;
            if (s.Jets.Count == 0)
            {
                airVerdict = NoText;
                r.Lines.Add("Воздушно-реактивный участок: " + NoText + " — реактивных двигателей нет, разбег с полосы невозможен.");
            }
            else
            {
                double flowTps = 0; // t/s of LiquidFuel at full throttle, sea-level rating
                bool badIsp = false;
                foreach (var e in s.Jets)
                {
                    if (e.IspSl <= 0 || e.LfRatio <= 0) { badIsp = true; continue; }
                    flowTps += e.ThrustSl / (e.IspSl * G0); // 1 kN·s/m = 1 t/s
                }
                airBurnT = flowTps * ProfileSeconds;

                double rhoAvg = RhoSeaLevel * Math.Exp(-ProfileAltitude / ScaleHeight);
                r.Lines.Add(string.Format(
                    "Воздушный участок: расход ≤ {0:F2} т LiquidFuel за {1:F0} с (полная тяга и Isp ур. моря).",
                    airBurnT, ProfileSeconds));
                r.Lines.Add(string.Format(
                    "  Допущения профиля: до {0:F0} км и {1:F0} м/с, средняя высота {2:F0} км (ρ = {3:F3} кг/м³).",
                    ProfileAltitude / 1000.0, HandoverSpeed, ProfileAltitude / 1000.0, rhoAvg));

                if (badIsp)
                {
                    airVerdict = NoDataText;
                    r.Lines.Add("  Isp или смесь у части реактивных двигателей неизвестны — " + NoDataText + ".");
                }
                else if (airBurnT <= 0)
                {
                    airVerdict = NoDataText;
                    r.Lines.Add("  Расход не рассчитан — " + NoDataText + ".");
                }
                else if (s.LfMassT <= 0)
                {
                    airVerdict = NoText;
                    r.Lines.Add("  На борту нет LiquidFuel — " + NoText + ".");
                }
                else
                {
                    double ratio = s.LfMassT / airBurnT;
                    airVerdict = ratio >= AirOkBand ? OkText : ratio >= AirBorderBand ? BorderText : NoText;
                    r.Lines.Add(string.Format(
                        "  Запас LF / верхняя оценка расхода = {0:F2} → {1} (границы: ≥ {2:F2} — хватит; {3:F2}..{4:F2} — погранично).",
                        ratio, airVerdict, AirOkBand, AirBorderBand, AirOkBand));
                }

                // Intake air supply vs demand over the assumed profile.
                if (airVerdict != NoDataText)
                {
                    double needUnitsS = 0;
                    foreach (var e in s.Jets)
                    {
                        if (e.IspSl <= 0 || e.LfRatio <= 0 || e.AirRatio <= 0) continue;
                        double flow = e.ThrustSl / (e.IspSl * G0); // t/s of LF
                        needUnitsS += (flow / Math.Max(s.LfDensity, 1e-9)) * (e.AirRatio / e.LfRatio);
                    }
                    double rhoAvg2 = RhoSeaLevel * Math.Exp(-ProfileAltitude / ScaleHeight);
                    double availKgS = s.IntakeAreaM2 * HandoverSpeed * rhoAvg2;
                    double availUnitsS = s.AirDensity > 0 ? (availKgS * 0.001) / s.AirDensity : 0;

                    if (s.IntakeCount == 0)
                    {
                        airVerdict = NoText;
                        r.Lines.Add("  Воздухозаборников нет — двигатели не получат воздух: " + NoText + ".");
                    }
                    else if (needUnitsS > 0)
                    {
                        r.Lines.Add(string.Format(
                            "  Воздух: нужно ≈ {0:F1} ед./с, доступно ≈ {1:F1} ед./с (захват = площадь × скорость × ρ; без запаса на угол атаки).",
                            needUnitsS, availUnitsS));
                        if (availUnitsS < needUnitsS * 0.7)
                        {
                            airVerdict = airVerdict == OkText ? BorderText : NoText;
                            r.Lines.Add("  ⚠ воздухозаборники дают менее 70 % потребности на профиле — тяга упадёт, расход вырастет → " + airVerdict + ".");
                        }
                        else if (availUnitsS < needUnitsS)
                        {
                            if (airVerdict == OkText) airVerdict = BorderText;
                            r.Lines.Add("  ⚠ запас воздуха менее 100 % потребности → " + airVerdict + ".");
                        }
                    }
                }
            }

            // ---------- rocket leg ----------
            string rocketVerdict;
            if (s.Rockets.Count == 0)
            {
                rocketVerdict = NoDataText;
                r.Lines.Add("Ракетный участок: " + NoDataText + " — пригодных ракетных двигателей нет.");
            }
            else if (body == null)
            {
                rocketVerdict = NoDataText;
                r.Lines.Add("Ракетный участок: " + NoDataText + " — не удалось определить целевое тело.");
            }
            else if (!s.DensitiesKnown)
            {
                rocketVerdict = NoDataText;
                r.Lines.Add("Ракетный участок: " + NoDataText + " — неизвестны плотности ресурсов.");
            }
            else
            {
                double R = body.Radius;
                double mu = body.gravParameter;
                double vc = Math.Sqrt(mu / (R + Math.Max(targetAltM, 1000)));
                double dv = vc + RocketLosses - HandoverSpeed;
                double ispVac = WeightedIsp(s.Rockets, true);
                double rAvg = OxMassPerLfMass(s);

                if (ispVac <= 0)
                {
                    rocketVerdict = NoDataText;
                    r.Lines.Add("Ракетный участок: " + NoDataText + " — Isp ракетных двигателей неизвестен.");
                }
                else
                {
                    double propNeed = s.TotalMassT * (1.0 - Math.Exp(-dv / (ispVac * G0)));
                    double lfAfterAir = Math.Max(s.LfMassT - airBurnT, 0);
                    double usable = rAvg > 0
                        ? Math.Min(lfAfterAir, s.OxMassT / rAvg) * (1.0 + rAvg)
                        : lfAfterAir;
                    double ratio = propNeed > 0 ? usable / propNeed : 0;
                    rocketVerdict = ratio >= RocketOkBand ? OkText : ratio >= RocketBorderBand ? BorderText : NoText;

                    r.Lines.Add(string.Format(
                        "Ракетный участок: Δv = {0:F0} м/с = {1:F0} (орбита {2:F0} км) + потери {3:F0} − передача {4:F0} м/с (допущения).",
                        dv, vc, targetAltM / 1000.0, RocketLosses, HandoverSpeed));
                    r.Lines.Add(string.Format(
                        "  Двигатели: Isp(вак.) ≈ {0:F0} с, тяга {1:F0} кN; топлива нужно ≈ {2:F2} т, в т.ч. окислитель ≈ {3:F2} т.",
                        ispVac, SumThrust(s.Rockets), propNeed, propNeed * rAvg / (1.0 + rAvg)));
                    r.Lines.Add(string.Format(
                        "  Доступно после воздушного участка: {0:F2} т (LF {1:F2} т + окислитель {2:F2} т; смесь {3:F2}:1 по массе).",
                        usable, lfAfterAir, s.OxMassT, rAvg));
                    r.Lines.Add(string.Format(
                        "  Запас / потребность = {0:F2} → {1} (границы: ≥ {2:F2} — хватит; {3:F2}..{4:F2} — погранично; запас 15 % — на точность потерь и Isp).",
                        ratio, rocketVerdict, RocketOkBand, RocketBorderBand, RocketOkBand));
                }
            }

            // ---------- wing area (informational, no verdict) ----------
            r.Lines.Add(string.Format(
                "Площадь несущих поверхностей: S = {0:F1} м² ({1} шт.; по deflectionLiftCoeff, модель stock).",
                s.WingAreaM2, s.WingParts));
            if (s.WingAreaM2 > 0 && s.TotalMassT > 0)
            {
                double loading = s.TotalMassT / s.WingAreaM2; // т/м²
                r.Lines.Add(string.Format(
                    "  Формула: нагрузка W = m/S = {0:F1} т / {1:F1} м² = {2:F3} т/м² = {3:F0} кг/м²;  S/m = {4:F2} м²/т.",
                    s.TotalMassT, s.WingAreaM2, loading, loading * 1000.0, s.WingAreaM2 / s.TotalMassT));
                r.Lines.Add("  Справочно, без порога «нормально/плохо»: универсальный критерий для SSTO не обоснован.");
            }
            else
            {
                r.Lines.Add("  Площадь крыла не обнаружена — " + NoDataText + " (считаются только явные ModuleLiftingSurface).");
            }

            if (s.Jets.Count > 0 && s.TotalMassT > 0)
            {
                double twr = SumThrust(s.Jets) / (s.TotalMassT * G0);
                r.Lines.Add(string.Format("  Тяга реактивных двигателей / вес = {0:F2} (справочно, без порога).", twr));
            }

            // ---------- overall ----------
            string overall = Worst(airVerdict, rocketVerdict);
            if (s.HasSolid) overall = Worst(overall, NoDataText);
            r.Overall = overall;
            r.Lines.Add("ИТОГ по оценке возможностей: " + overall);

            bool block = false;
            string reason = "";
            if (s.Jets.Count == 0) { block = true; reason = "нет воздушно-реактивных двигателей — взлёт с полосы невозможен"; }
            else if (s.Rockets.Count == 0) { block = true; reason = "нет ракетных двигателей — выход на орбиту невозможен"; }
            else if (s.HasSolid) { block = true; reason = "твердотопливные двигатели не поддерживаются автоматикой"; }
            else if (rocketVerdict == NoText) { block = true; reason = "ракетный участок: " + NoText; }
            else if (rocketVerdict == NoDataText) { block = true; reason = "ракетный участок: " + NoDataText; }
            else if (airVerdict == NoText) { block = true; reason = "воздушный участок: " + NoText; }
            else if (airVerdict == NoDataText) { block = true; reason = "воздушный участок: " + NoDataText; }
            else if (!s.DensitiesKnown) { block = true; reason = "неизвестны плотности ресурсов"; }

            r.CanStart = !block;
            r.BlockReason = reason;
            if (block)
                r.Lines.Add("Старт автопилота заблокирован: " + reason + ".");
            else if (overall == BorderText)
                r.Lines.Add("⚠ оценка пограничная — старт разрешён, но результат не гарантирован.");
            return r;
        }
    }
}
