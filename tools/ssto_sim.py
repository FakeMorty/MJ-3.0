#!/usr/bin/env python3
"""Validation for the MJSSTO addon (assessment formulas + autopilot profile).

Mirrors, line for line, the constants and formulas of:
  src/MJSSTO/Assessment.cs   (verdicts: "вероятно хватит" / "погранично" /
                              "вероятно не хватит" / "недостаточно данных")
  src/MJSSTO/Pilot.cs        (phases: roll, climb, switching, rocket,
                              coast, circularize)

Run:  python3 tools/ssto_sim.py     (exit 0 = all tests pass)
"""
import math
import sys

# --- Assessment.cs constants -------------------------------------------------
G0 = 9.80665
RHO0 = 1.225
SCALE_H = 8500.0
PROFILE_SECONDS = 180.0
PROFILE_ALT = 9000.0
HANDOVER_SPEED = 600.0
ROCKET_LOSSES = 1300.0
ROCKET_OK = 1.15
ROCKET_BORDER = 1.0
AIR_OK = 1.0
AIR_BORDER = 0.85

OK = "вероятно хватит"
BORDER = "погранично"
NO = "вероятно не хватит"
NODATA = "недостаточно данных"
NA = "не применяется"

# --- KSP constants -----------------------------------------------------------
MU = 3.5316e12          # Kerbin gravitational parameter, m^3/s^2
R_KERBIN = 600000.0     # Kerbin radius, m
RHO_LF = 0.005          # t/unit
RHO_OX = 0.005          # t/unit
RHO_AIR_UNIT = 0.0005   # t/unit (game unit of IntakeAir, assumption)
KSC_ASL = 70.0          # m, runway altitude

# --- Pilot.cs constants ------------------------------------------------------
ROTATE_SPEED = 60.0
ROLL_TIMEOUT = 150.0
ROLL_RUNWAY_LIMIT = 2500.0
CLIMB_LIFTOFF_TIMEOUT = 60.0
GEAR_UP_AGL = 300.0
LEVEL_OFF_START = 15000.0
LEVEL_OFF_END = 20000.0
SWITCH_ALT = 20000.0
SWITCH_SPEED = 550.0
SWITCH_MAX_SPEED = 1100.0
STARVE_ALT = 12000.0
TURN_RATE = 1.5         # deg/s
PITCH_RATE = 3.0        # deg/s
ROCKET_PITCH_LEAD = 2.0
AP_CUT_MARGIN = 2000.0
CIRC_GAP = 10000.0
CIRC_GAMMA = 2.0
AP_LOST = 5000.0
PE_DONE = 500.0
CIRC_MAX_BURN = 400.0
SWITCH_SETTLE = 2.0
COAST_TIMEOUT = 900.0


# ============================================================================
# Assessment (mirror of Assessment.cs)
# ============================================================================
def worst(a, b):
    if a == NA:
        return b
    if b == NA:
        return a
    rank = {OK: 3, BORDER: 2, NO: 1}
    return a if rank.get(a, 0) <= rank.get(b, 0) else b


def assess(craft, target_alt=80000.0):
    """craft: dict with mass, lf_mass, ox_mass, jets, rockets, intake_area,
    densities_known, has_solid, has_unknown.
    jet/rocket: thrust_sl, isp_sl, isp_vac, lf_ratio, ox_ratio, air_ratio."""
    lines = []
    m = craft["mass"]
    lf = craft["lf_mass"]
    ox = craft["ox_mass"]
    jets = craft["jets"]
    rockets = craft["rockets"]
    area = craft.get("intake_area", 0.0)

    # --- air leg ---
    air_verdict = NA
    air_burn = 0.0
    if not jets:
        air_verdict = NO
        lines.append("air: no jet engines -> " + NO)
    else:
        flow = 0.0
        bad_isp = False
        for e in jets:
            if e["isp_sl"] <= 0 or e["lf_ratio"] <= 0:
                bad_isp = True
                continue
            flow += e["thrust_sl"] / (e["isp_sl"] * G0)   # t/s
        air_burn = flow * PROFILE_SECONDS
        if bad_isp:
            air_verdict = NODATA
        elif lf <= 0:
            air_verdict = NO
            lines.append("air: no LiquidFuel on board -> " + NO)
        else:
            ratio = lf / air_burn
            air_verdict = OK if ratio >= AIR_OK else (BORDER if ratio >= AIR_BORDER else NO)
            lines.append("air: lf/upper-bound-burn = %.2f -> %s" % (ratio, air_verdict))
            if air_verdict != NO and area <= 0:
                air_verdict = NO
                lines.append("air: no intakes -> " + NO)
            elif air_verdict != NO:
                need = 0.0
                for e in jets:
                    if e["isp_sl"] <= 0 or e["lf_ratio"] <= 0 or e.get("air_ratio", 0) <= 0:
                        continue
                    f = e["thrust_sl"] / (e["isp_sl"] * G0)
                    need += (f / RHO_LF) * (e["air_ratio"] / e["lf_ratio"])
                rho_avg = RHO0 * math.exp(-PROFILE_ALT / SCALE_H)
                avail_kg = area * HANDOVER_SPEED * rho_avg
                avail = (avail_kg * 0.001) / RHO_AIR_UNIT
                if need > 0:
                    lines.append("air: need %.1f u/s, avail %.1f u/s" % (need, avail))
                    if avail < need * 0.7:
                        air_verdict = BORDER if air_verdict == OK else NO
                        lines.append("air: intake shortfall <70%% -> %s" % air_verdict)
                    elif avail < need:
                        if air_verdict == OK:
                            air_verdict = BORDER
                        lines.append("air: intake shortfall <100%% -> %s" % air_verdict)

    # --- rocket leg ---
    if not rockets:
        rocket_verdict = NODATA
        lines.append("rocket: no rocket engines -> " + NODATA)
    else:
        vc = math.sqrt(MU / (R_KERBIN + max(target_alt, 1000)))
        dv = vc + ROCKET_LOSSES - HANDOVER_SPEED
        tsum = sum(e["thrust_sl"] for e in rockets if e["isp_vac"] > 0)
        isp_v = (sum(e["thrust_sl"] * e["isp_vac"] for e in rockets if e["isp_vac"] > 0) / tsum
                 if tsum > 0 else 0.0)
        r_num = r_den = 0.0
        for e in rockets:
            if e.get("ox_ratio", 0) > 0 and e["lf_ratio"] > 0:
                rm = (e["ox_ratio"] * RHO_OX) / (e["lf_ratio"] * RHO_LF)
                r_num += e["thrust_sl"] * rm
                r_den += e["thrust_sl"]
        r_avg = (r_num / r_den) if r_den > 0 else 0.0

        if isp_v <= 0:
            rocket_verdict = NODATA
            lines.append("rocket: unknown Isp -> " + NODATA)
        else:
            prop_need = m * (1.0 - math.exp(-dv / (isp_v * G0)))
            lf_after_air = max(lf - air_burn, 0.0)
            usable = (min(lf_after_air, ox / r_avg) * (1.0 + r_avg)) if r_avg > 0 else lf_after_air
            ratio = usable / prop_need if prop_need > 0 else 0.0
            rocket_verdict = OK if ratio >= ROCKET_OK else (BORDER if ratio >= ROCKET_BORDER else NO)
            lines.append("rocket: dv=%.0f isp=%.0f need=%.2f t usable=%.2f t ratio=%.2f -> %s"
                         % (dv, isp_v, prop_need, usable, ratio, rocket_verdict))

    overall = worst(air_verdict, rocket_verdict)
    if craft.get("has_solid"):
        overall = worst(overall, NODATA)

    block = None
    if not jets:
        block = "no jets"
    elif not rockets:
        block = "no rockets"
    elif craft.get("has_solid"):
        block = "solids"
    elif rocket_verdict in (NO, NODATA):
        block = "rocket: " + rocket_verdict
    elif air_verdict in (NO, NODATA):
        block = "air: " + air_verdict
    elif not craft.get("densities_known", True):
        block = "densities"

    return {"overall": overall, "can_start": block is None, "block": block, "lines": lines}


# ============================================================================
# Flight profile (mirror of Pilot.cs)
# ============================================================================
def orbital_altitudes(h, v, gamma):
    """Return (apoapsis, periapsis) altitudes in metres for a 2D state."""
    r = R_KERBIN + h
    eps = v * v / 2.0 - MU / r
    a = -MU / (2.0 * eps)
    j = r * v * math.cos(gamma)
    e = math.sqrt(max(0.0, 1.0 + 2.0 * eps * j * j / (MU * MU)))
    return a * (1.0 + e) - R_KERBIN, a * (1.0 - e) - R_KERBIN


def slew(cur, target, step):
    d = target - cur
    while d > 180:
        d -= 360
    while d < -180:
        d += 360
    return cur + max(-step, min(step, d))


def gamma_rate(thrust, theta, gamma, v, rho, m, wing, h):
    """Powered flight-path dynamics: normal thrust vs gravity vs planet
    curvature, lift from the angle of attack (CL_alpha = 3.5 /rad,
    stall-clamped at +-15 deg). thrust in kN, m in t, returns rad/s."""
    a_eff = max(-0.26, min(0.26, theta - gamma))
    q = 0.5 * rho * v * v
    lift = q * wing * 3.5 * a_eff            # N
    vn = max(v, 1.0)
    r = R_KERBIN + max(h, 0.0)
    return (thrust * math.sin(a_eff)) / (m * vn) \
        - (MU / (r * r)) * math.cos(gamma) / vn \
        + lift / (1000.0 * m * vn) \
        + v * math.cos(gamma) / r


def fly(craft, target_alt=80000.0, target_inc=0.0, dt=0.25):
    """Fly the profile; return dict(status, reason, ap, pe, heading,
    fuel_used_air, fuel_used_rocket, log)."""
    jets = craft["jets"]
    rockets = craft["rockets"]
    intake_area = craft.get("intake_area", 0.0)
    m = craft["mass"]
    lf = craft["lf_mass"]
    ox = craft["ox_mass"]
    wing = craft.get("wing_area", 20.0)
    cda = craft.get("cda", 0.7)
    t_jet = sum(e["thrust_sl"] for e in jets)
    isp_jet = (sum(e["thrust_sl"] * e["isp_sl"] for e in jets if e["isp_sl"] > 0)
               / max(sum(e["thrust_sl"] for e in jets if e["isp_sl"] > 0), 1e-9))
    t_rocket = sum(e["thrust_sl"] for e in rockets)
    isp_rocket = (sum(e["thrust_sl"] * e["isp_vac"] for e in rockets if e["isp_vac"] > 0)
                  / max(sum(e["thrust_sl"] for e in rockets if e["isp_vac"] > 0), 1e-9))
    r_avg = 0.0
    if rockets and rockets[0]["lf_ratio"] > 0 and rockets[0].get("ox_ratio", 0) > 0:
        r_avg = rockets[0]["ox_ratio"] / rockets[0]["lf_ratio"]
    jet_flow = t_jet / (isp_jet * G0) if isp_jet > 0 else 0.0       # t/s LF
    rocket_flow = t_rocket / (isp_rocket * G0) if isp_rocket > 0 else 0.0  # t/s total

    # launch azimuth (mirror Pilot.LaunchAzimuth)
    lat = 0.0  # KSC
    inc = abs(target_inc)
    sin_az = math.cos(math.radians(inc)) / max(math.cos(math.radians(lat)), 1e-6)
    sin_az = min(1.0, max(-1.0, sin_az))
    az = math.degrees(math.asin(sin_az))
    if target_inc < 0:
        az = (360.0 - az) % 360.0

    phase = "roll"
    h = KSC_ASL
    x = 0.0
    v = 0.0
    gamma = 0.0            # rad
    theta = 0.0            # rad, commanded pitch
    heading = az + 30.0    # start 30° off the launch azimuth
    t = 0.0
    phase_t0 = 0.0
    roll_dist = 0.0
    airborne = False
    gear_up = False
    jets_on = True
    rockets_on = False
    used_air = 0.0
    used_rocket = 0.0
    log = []

    def rockets_running():
        return rockets_on and rocket_flow > 0 and (lf > 1e-9 and (r_avg <= 0 or ox > 1e-9))

    while t < 3600.0:
        t += dt
        rho = RHO0 * math.exp(-max(h - KSC_ASL, 0.0) / SCALE_H)
        g_loc = MU / ((R_KERBIN + max(h, 0.0)) ** 2)
        ap_a, pe_a = orbital_altitudes(h, v, gamma)
        vs = v * math.sin(gamma)

        if phase == "roll":
            thrust = t_jet if (jets_on and lf > 1e-9) else 0.0
            a = thrust / m - 0.02 * G0 - 0.5 * rho * v * v * cda / (1000.0 * m)
            v = max(v + a * dt, 0.0)
            x += v * dt
            roll_dist = x
            if jets_on and lf > 1e-9:
                burn = min(jet_flow * dt, lf)
                lf -= burn
                used_air += burn
            if v >= ROTATE_SPEED:
                # can the wing lift the ship at rotation speed?
                l_av = 0.5 * rho * v * v * wing * 1.2   # N
                if l_av >= m * G0 * math.cos(math.radians(10.0)) * 1000.0:
                    phase = "climb"
                    phase_t0 = t
                    theta = math.radians(10.0)
                    gamma = math.radians(10.0)
                    airborne = True
                    log.append("t=%.0f liftoff at %.0f m/s" % (t, v))
            if t - phase_t0 > 10.0 and thrust <= 0.0:
                return dict(status="fail", reason="не разбегается — двигатели не запустились",
                            ap=ap_a, pe=pe_a, heading=heading,
                            used_air=used_air, used_rocket=used_rocket, log=log)
            if t - phase_t0 > ROLL_TIMEOUT and v < ROTATE_SPEED * 0.9:
                return dict(status="fail", reason="разбег слишком медленный", ap=ap_a, pe=pe_a,
                            heading=heading, used_air=used_air, used_rocket=used_rocket, log=log)
            if roll_dist > ROLL_RUNWAY_LIMIT:
                return dict(status="fail", reason="не отрывился за пределами полосы",
                            ap=ap_a, pe=pe_a, heading=heading,
                            used_air=used_air, used_rocket=used_rocket, log=log)

        elif phase == "climb":
            # heading slew to azimuth
            heading = slew(heading, az, TURN_RATE * dt)
            if h < LEVEL_OFF_START:
                pitch_cmd = 10.0
            elif h >= LEVEL_OFF_END:
                pitch_cmd = 2.0
            else:
                pitch_cmd = 10.0 + (2.0 - 10.0) * (h - LEVEL_OFF_START) / (LEVEL_OFF_END - LEVEL_OFF_START)
            theta = slew(math.degrees(theta), pitch_cmd, PITCH_RATE * dt)
            theta = math.radians(theta)
            thrust = t_jet if (jets_on and lf > 1e-9) else 0.0
            a_t = thrust * math.cos(theta - gamma) / m - 0.5 * rho * v * v * cda / (1000.0 * m) - g_loc * math.sin(gamma)
            gamma += gamma_rate(thrust, theta, gamma, v, rho, m, wing, h) * dt
            v = max(v + a_t * dt, 0.0)
            h += v * math.sin(gamma) * dt
            x += v * math.cos(gamma) * dt
            if jets_on and lf > 1e-9:
                burn = min(jet_flow * dt, lf)
                lf -= burn
                used_air += burn
            if not gear_up and h - KSC_ASL > GEAR_UP_AGL:
                gear_up = True
            if h <= KSC_ASL + 1.0 and not airborne:
                if t - phase_t0 > CLIMB_LIFTOFF_TIMEOUT:
                    return dict(status="fail", reason="не отрывается — мало площади крыла или тяги",
                                ap=ap_a, pe=pe_a, heading=heading,
                                used_air=used_air, used_rocket=used_rocket, log=log)
            starving = intake_area <= 0 and h > STARVE_ALT and v > 100
            if (h >= SWITCH_ALT and v >= SWITCH_SPEED) or v >= SWITCH_MAX_SPEED or starving:
                phase = "switching"
                phase_t0 = t
                jets_on = False
                rockets_on = True
                log.append("t=%.0f engine mode switch at h=%.0f m v=%.0f m/s" % (t, h, v))
            if v * math.sin(gamma) < -30 and h - KSC_ASL < 1000:
                return dict(status="fail", reason="пикирование на наборе", ap=ap_a, pe=pe_a,
                            heading=heading, used_air=used_air, used_rocket=used_rocket, log=log)

        elif phase == "switching":
            theta = math.radians(max(math.degrees(theta), 3.0))
            if t - phase_t0 >= SWITCH_SETTLE:
                if not rockets_running():
                    return dict(status="fail", reason="ракетные двигатели не запустились",
                                ap=ap_a, pe=pe_a, heading=heading,
                                used_air=used_air, used_rocket=used_rocket, log=log)
                phase = "rocket"
                phase_t0 = t
                log.append("t=%.0f rocket phase" % t)

        elif phase == "rocket":
            heading = slew(heading, az, TURN_RATE * dt)
            gamma_deg = math.degrees(gamma)
            pitch_cmd = max(gamma_deg + ROCKET_PITCH_LEAD, 0.0)
            theta = math.radians(slew(math.degrees(theta), pitch_cmd, PITCH_RATE * dt))
            thrust = t_rocket if rockets_running() else 0.0
            a_t = thrust * math.cos(theta - gamma) / m - 0.5 * rho * v * v * cda / (1000.0 * m) - g_loc * math.sin(gamma)
            gamma += gamma_rate(thrust, theta, gamma, v, rho, m, wing, h) * dt
            v = max(v + a_t * dt, 0.0)
            h += v * math.sin(gamma) * dt
            x += v * math.cos(gamma) * dt
            if rockets_running() and thrust > 0:
                # total mass flow splits LF/OX by the mass ratio of the mix
                cap = (min(lf, ox / r_avg) * (1.0 + r_avg)) if r_avg > 0 else lf
                burn = min(rocket_flow * dt, cap)
                lf -= burn / (1.0 + r_avg) if r_avg > 0 else burn
                if r_avg > 0:
                    ox -= burn * r_avg / (1.0 + r_avg)
                used_rocket += burn
            if not rockets_running():
                return dict(status="fail", reason="топливо ракетного участка исчерпано",
                            ap=ap_a, pe=pe_a, heading=heading,
                            used_air=used_air, used_rocket=used_rocket, log=log)
            if ap_a >= target_alt + AP_CUT_MARGIN:
                phase = "coast"
                phase_t0 = t
                log.append("t=%.0f apoapsis cut at %.0f m" % (t, ap_a))

        elif phase == "coast":
            thrust = 0.0
            a_t = -0.5 * rho * v * v * cda / (1000.0 * m) - g_loc * math.sin(gamma)
            theta = gamma  # prograde attitude; ballistic arc with planet curvature
            gamma += (- g_loc * math.cos(gamma) / max(v, 1.0)
                      + v * math.cos(gamma) / (R_KERBIN + max(h, 0.0))) * dt
            v = max(v + a_t * dt, 0.0)
            h += v * math.sin(gamma) * dt
            x += v * math.cos(gamma) * dt
            gamma_deg = abs(math.degrees(gamma))
            if ap_a < target_alt - AP_LOST:
                phase = "rocket"
                phase_t0 = t
                log.append("t=%.0f apoapsis lost -> re-burn" % t)
            elif ap_a >= target_alt - AP_LOST and (ap_a - h) < CIRC_GAP and gamma_deg < CIRC_GAMMA:
                phase = "circularize"
                phase_t0 = t
                log.append("t=%.0f circularisation burn (ap-pe gap %.0f m)" % (t, ap_a - pe_a))
            elif t - phase_t0 > COAST_TIMEOUT:
                return dict(status="fail", reason="не добрался до апогея", ap=ap_a, pe=pe_a,
                            heading=heading, used_air=used_air, used_rocket=used_rocket, log=log)

        elif phase == "circularize":
            theta = gamma
            thrust = t_rocket if rockets_running() else 0.0
            a_t = thrust / m - 0.5 * rho * v * v * cda / (1000.0 * m) - g_loc * math.sin(gamma)
            gamma += (- g_loc * math.cos(gamma) / max(v, 1.0)
                      + v * math.cos(gamma) / (R_KERBIN + max(h, 0.0))) * dt
            v = max(v + a_t * dt, 0.0)
            h += v * math.sin(gamma) * dt
            x += v * math.cos(gamma) * dt
            if rockets_running() and thrust > 0:
                cap = (min(lf, ox / r_avg) * (1.0 + r_avg)) if r_avg > 0 else lf
                burn = min(rocket_flow * dt, cap)
                lf -= burn / (1.0 + r_avg) if r_avg > 0 else burn
                if r_avg > 0:
                    ox -= burn * r_avg / (1.0 + r_avg)
                used_rocket += burn
            ap_a, pe_a = orbital_altitudes(h, v, gamma)
            if pe_a >= target_alt - PE_DONE and ap_a >= target_alt - AP_LOST:
                return dict(status="orbit", reason="ok", ap=ap_a, pe=pe_a, heading=heading,
                            used_air=used_air, used_rocket=used_rocket, log=log)
            if ap_a < target_alt - AP_LOST:
                phase = "rocket"
                phase_t0 = t
            elif not rockets_running():
                return dict(status="fail", reason="топливо исчерпано до выхода на круговую орбиту",
                            ap=ap_a, pe=pe_a, heading=heading,
                            used_air=used_air, used_rocket=used_rocket, log=log)
            elif t - phase_t0 > CIRC_MAX_BURN:
                return dict(status="fail", reason="слишком долгая корректирующая тяга",
                            ap=ap_a, pe=pe_a, heading=heading,
                            used_air=used_air, used_rocket=used_rocket, log=log)

    return dict(status="fail", reason="таймаут 3600 с", ap=ap_a, pe=pe_a, heading=heading,
                used_air=used_air, used_rocket=used_rocket, log=log)


# ============================================================================
# Reference configurations
# ============================================================================
def jet(thrust, isp_sl, air_ratio=15.0, lf_ratio=9.0):
    return dict(thrust_sl=thrust, isp_sl=isp_sl, isp_vac=isp_sl * 1.8,
                lf_ratio=lf_ratio, ox_ratio=0.0, air_ratio=air_ratio)


def rocket(thrust, isp_vac, lf_ratio=9.0, ox_ratio=11.0):
    return dict(thrust_sl=thrust, isp_sl=isp_sl_fallback(isp_vac), isp_vac=isp_vac,
                lf_ratio=lf_ratio, ox_ratio=ox_ratio, air_ratio=0.0)


def isp_sl_fallback(isp_vac):
    return isp_vac * 0.85


def base_craft():
    """A plausible RAPIER-class SSTO: dry ~11 t, plenty of propellant."""
    return dict(
        mass=55.4,            # t, incl. propellant
        lf_mass=20.0,         # t
        ox_mass=24.4,         # t (mix 1.222:1 by mass)
        jets=[jet(190.0, 2500.0), jet(190.0, 2500.0)],
        rockets=[rocket(250.0, 350.0), rocket(250.0, 350.0)],
        intake_area=1.0,
        wing_area=40.0,
        cda=0.7,
        densities_known=True,
        has_solid=False,
        has_unknown=False,
    )


# ============================================================================
# Tests
# ============================================================================
def main():
    passed = failed = 0

    def check(name, cond, detail=""):
        nonlocal passed, failed
        if cond:
            passed += 1
            print("  PASS  %s" % name)
        else:
            failed += 1
            print("  FAIL  %s  %s" % (name, detail))

    print("== assessment verdicts ==")
    c = base_craft()
    a = assess(c)
    check("ample craft -> вероятно хватит", a["overall"] == OK and a["can_start"],
          "%s block=%s" % (a["overall"], a["block"]))

    c2 = base_craft()
    c2["ox_mass"] = 10.0
    a2 = assess(c2)
    check("starved oxidizer -> вероятно не хватит + blocked",
          a2["overall"] == NO and not a2["can_start"], "%s" % a2["overall"])

    c3 = base_craft()
    c3["rockets"] = []
    a3 = assess(c3)
    check("jets only -> недостаточно данных + blocked",
          a3["overall"] == NODATA and not a3["can_start"], "%s" % a3["overall"])

    c4 = base_craft()
    c4["intake_area"] = 0.0
    a4 = assess(c4)
    check("no intakes -> air blocked", not a4["can_start"] and "air" in (a4["block"] or ""),
          "%s" % a4["block"])

    c5 = base_craft()
    c5["lf_mass"] = 1.0
    a5 = assess(c5)
    check("1 t of LF -> air no + blocked", a5["overall"] == NO and not a5["can_start"],
          "%s" % a5["overall"])

    c6 = base_craft()
    c6["has_solid"] = True
    a6 = assess(c6)
    check("solid boosters -> недостаточно данных + blocked",
          a6["overall"] == NODATA and not a6["can_start"], "%s" % a6["overall"])

    # borderline: tune oxidizer so usable/need lands in [1.0, 1.15)
    cb = base_craft()
    for ox in [x * 0.1 for x in range(100, 240)]:
        cb["ox_mass"] = ox
        if assess(cb)["overall"] == BORDER:
            break
    check("tuned craft -> погранично", assess(cb)["overall"] == BORDER,
          "ox=%.1f -> %s" % (cb["ox_mass"], assess(cb)["overall"]))

    # small intake -> downgraded but not dead
    c7 = base_craft()
    c7["intake_area"] = 0.01
    a7 = assess(c7)
    check("marginal intakes -> downgraded from ok",
          a7["overall"] in (BORDER, NO), "%s" % a7["overall"])

    print("== flight profile ==")
    c = base_craft()
    r = fly(c)
    check("reference SSTO reaches orbit", r["status"] == "orbit",
          "%s: %s ap=%.0f pe=%.0f" % (r["status"], r["reason"], r["ap"], r["pe"]))
    if r["status"] == "orbit":
        check("orbit near target (pe>=79.5 km)", r["pe"] >= 79500.0, "pe=%.0f" % r["pe"])
        check("apoapsis kept (ap>=79.5 km)", r["ap"] >= 79500.0, "ap=%.0f" % r["ap"])
        check("assessment agreed (ok)", assess(base_craft())["overall"] == OK)
        r_mix = 11.0 / 9.0  # OX/LF mass ratio of the reference engines
        lf_left = c["lf_mass"] - r["used_air"] - r["used_rocket"] / (1.0 + r_mix)
        ox_left = c["ox_mass"] - r["used_rocket"] * r_mix / (1.0 + r_mix)
        check("propellant not negative", lf_left >= -0.01 and ox_left >= -0.01,
              "lf=%.3f ox=%.3f" % (lf_left, ox_left))
        check("heading converged to azimuth", abs(r["heading"] - 90.0) < 5.0,
              "heading=%.1f" % r["heading"])
        print("    log: " + " | ".join(r["log"]))

    # starved oxidizer: assessment blocks; if forced to fly it must abort honestly
    cb = base_craft()
    cb["ox_mass"] = 8.0
    ab = assess(cb)
    check("starved craft blocked before flight", not ab["can_start"])
    rb = fly(cb)
    check("starved craft aborts in flight (no fake success)",
          rb["status"] == "fail", "%s %s" % (rb["status"], rb["reason"]))

    # weak jets: takeoff never completes -> honest abort
    cw = base_craft()
    cw["jets"] = [jet(7.5, 2500.0), jet(7.5, 2500.0)]
    rw = fly(cw)
    check("weak thrust aborts on the runway",
          rw["status"] == "fail" and rw["reason"] in
          ("разбег слишком медленный", "не отрывился за пределами полосы",
           "не отрывается — мало площади крыла или тяги"),
          "%s %s" % (rw["status"], rw["reason"]))

    # tiny wing: cannot lift off -> honest abort
    ct = base_craft()
    ct["wing_area"] = 3.0
    rt = fly(ct)
    check("tiny wing aborts (cannot lift off)",
          rt["status"] == "fail" and "отрыв" in rt["reason"],
          "%s %s" % (rt["status"], rt["reason"]))

    # no jets at all cannot even be assessed as startable
    cn = base_craft()
    cn["jets"] = []
    check("jets-only-rocket craft blocked", not assess(cn)["can_start"])

    print()
    print("passed %d, failed %d" % (passed, failed))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
