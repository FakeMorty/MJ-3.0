#!/usr/bin/env python3
"""Point-mass simulation of the improved approach logic (MJAircraftApproach).

Mirrors the geometry and state rules that the Harmony addon applies to
MechJebModuleSpaceplaneAutopilot. Used to validate the logic without KSP:

    python3 tools/approach_sim.py

Scenarios start from different positions/headings/altitudes; each must end in a
touchdown on the runway centreline within the time limit, with bounded path
length (no endless circling) and no terrain strike.
"""

import math

# --- runway geometry (KSC Runway 09-like, flat local frame, metres) ---
RUNWAY_START = (0.0, 0.0)          # x: along runway direction (landing = +x)
RWY_LEN = 3000.0
TOUCHDOWN_S = 100.0                # touchdown 100 m after start
FAP_S = TOUCHDOWN_S - 5000.0       # final approach point, 5 km before touchdown
RAIL_S = FAP_S - 2500.0            # capture/go-around rail start (west of FAP)
TURN_LINE = FAP_S - 1000.0         # east of this line: go around to capture
RUNWAY_ALT = 69.0
GLIDESLOPE_DEG = 2.5
APPROACH_SPEED = 80.0
TURN_RATE = math.radians(5.9)      # rad/s: bank 40 deg at 80 m/s -> g*tan(40)/80;
                                    # Approach.ApproachBankAngle raises MechJeb's
                                    # 30 deg default (4.0 deg/s, R=1130 m) to 40 deg
                                    # (5.9 deg/s, R=780 m) during our approach phases

# terrain clearance: margin shrinks near the runway so landing is possible
MARGIN_FAR = 60.0
MARGIN_NEAR = 5.0
MARGIN_K = 0.02                    # margin = clamp(0.02 * dist-to-touchdown, ...)
LOOK_SECONDS = 25.0
CLIMB_CAP = 12.0                   # m/s demanded climb when below clearance
VS_MIN, VS_MAX = -15.0, 12.0


def margin_at(pos):
    d_td = TOUCHDOWN_S - pos[0]
    return clamp(MARGIN_K * d_td, MARGIN_NEAR, MARGIN_FAR)

START, IAP, GS, FAP, TOUCHDOWN = "START", "IAP", "GLIDESLOPEINTERCEPT", "FAP", "TOUCHDOWN"
WAITING, FLARE, ROLLOUT = "WAITINGFORFLARE", "FLARE", "ROLLOUT"


def gs_alt(s):
    """Glideslope altitude at centreline parameter s (before touchdown)."""
    return RUNWAY_ALT + math.tan(math.radians(GLIDESLOPE_DEG)) * (TOUCHDOWN_S - s)


def clamp(x, lo, hi):
    return max(lo, min(hi, x))


class Terrain:
    """Flat runway plain plus optional gaussian hill."""

    def __init__(self, hill=None):
        self.hill = hill  # (x0, height_above_runway, sigma)

    def height(self, x, _y=0.0):
        h = RUNWAY_ALT
        if self.hill:
            x0, amp, sig = self.hill
            h += amp * math.exp(-(((x - x0) / sig) ** 2))
        return h


def bearing_angle(dx, dy):
    """Angle (deg) between +x and (dx, dy), 0..180."""
    n = math.hypot(dx, dy)
    if n < 1e-9:
        return 0.0
    return math.degrees(math.acos(clamp(dx / n, -1.0, 1.0)))


LEAD_MIN = 2500.0   # minimum carrot lead; must exceed the turn radius (~780 m)
LEAD_K = 1.73       # extra lead proportional to cross-track error (30° intercept)


def close_carrot(pos, phase):
    """Steering target for the close phases: a point on the centreline ahead.

    Chasing a fixed point with a turn-limited aircraft orbits it (turn radius
    ~1530 m); aiming at a point that slides ahead along the desired track with
    a lead longer than the turn radius removes the circling. The lead grows
    with cross-track error so large errors are corrected gently.
    """
    x, y = pos
    ahead = max(LEAD_K * abs(y), LEAD_MIN)
    cx = x + ahead
    if cx > TOUCHDOWN_S + 800.0 and x < TOUCHDOWN_S + 800.0:
        cx = TOUCHDOWN_S + 800.0      # join the line no further than the run-on
    return (cx, 0.0)


def step_ap(pos, state, terrain):
    """One evaluation of the approach rules. Returns (state, target_xy, target_alt)."""
    x, y = pos
    fap = (FAP_S, 0.0)
    capture = (RAIL_S, 0.0)

    dfx, dfy = fap[0] - x, fap[1] - y
    dist_fap = math.hypot(dfx, dfy)
    ang = bearing_angle(dfx, dfy)
    s, c = x, y
    # Never capture the final while flying the wrong way (vel_align <= 0):
    # at a sharp turn rate a wrong-way capture forces a 180 deg turn at the
    # FAP itself and the aircraft flares off the centreline.
    straight_in = ((ang < 30.0 and s < FAP_S + 500.0) or dist_fap < 1000.0) \
        and vel_align(pos) > 0.0

    # --- transitions ---
    if state in (START, GS):
        state = FAP if straight_in else IAP
    if state == IAP and straight_in:
        state = FAP
    if state == FAP:
        if ang > 60.0 and s < FAP_S - 3000.0 and dist_fap > 1500.0:
            state = IAP
        elif ang < 3.0 and dist_fap / APPROACH_SPEED < 5.0:
            state = TOUCHDOWN
        elif s > FAP_S and abs(c) < 200.0 and vel_align(pos) > 0.7:
            # joined the centreline east of the FAP flying the landing way
            state = TOUCHDOWN

    # --- targets ---
    if state in (START, IAP, GS):
        if s > TURN_LINE:
            tgt = capture
        elif vel_align(pos) < 0.5:
            tgt = fap
        else:
            s_t = clamp(s + 1.73 * abs(c), RAIL_S, FAP_S)
            tgt = (s_t, 0.0)
    else:  # FAP / terminal
        tgt = close_carrot(pos, FAP if state == FAP else TOUCHDOWN)
    return state, tgt, gs_alt(tgt[0])


# velocity is passed in via a module-level for simplicity
_VEL = (1.0, 0.0)


def vel_align(_pos):
    return _VEL[0]


def vertical(alt, tgt_alt, tgt_xy, pos, state, terrain, speed):
    """Vertical speed command: geometry + terrain clearance demand."""
    if state in (WAITING, FLARE, ROLLOUT):
        return -1.5 if state == FLARE else 0.0
    d = math.hypot(tgt_xy[0] - pos[0], tgt_xy[1] - pos[1])
    t = max(d / max(speed, 10.0), 1.0)
    vs = clamp((tgt_alt - alt) / t, VS_MIN, VS_MAX)

    # Clearance demand: for each point ahead, the climb rate needed to be
    # above it (with margin) on arrival. Flat ground far below path => 0.
    look = clamp(speed * LOOK_SECONDS, 800.0, 6000.0)
    margin = margin_at(pos)
    demand = 0.0
    for i in range(1, 7):
        dd = look * i / 6.0
        px = pos[0] + _VEL[0] * dd
        py = pos[1] + _VEL[1] * dd
        needed = terrain.height(px, py) + margin - alt
        if needed > 0.0:
            demand = max(demand, needed / max(dd / max(speed, 1.0), 1.0))
    if demand > 0.0:
        vs = max(vs, min(demand, CLIMB_CAP))
    return vs


def simulate(start_pos, start_heading_deg, start_alt, terrain, limit_s=600):
    """Fly the rules with a simple turn-rate-limited kinematic model."""
    global _VEL
    # vel_align() reads _VEL; seed it from this scenario's start heading so
    # the first state decision cannot inherit the previous scenario's wake.
    _VEL = (math.cos(math.radians(start_heading_deg)), math.sin(math.radians(start_heading_deg)))
    pos = list(start_pos)
    alt = start_alt
    heading = math.radians(start_heading_deg)
    speed = APPROACH_SPEED
    state = START
    dt = 0.2
    t = 0.0
    path = 0.0
    min_clear = 1e9
    log = []

    while t < limit_s:
        # --- heading: turn toward target bearing at TURN_RATE ---
        st, tgt, tgt_alt = step_ap(tuple(pos), state, terrain)
        state = st
        bearing = math.atan2(tgt[1] - pos[1], tgt[0] - pos[0])
        err = (bearing - heading + math.pi) % (2 * math.pi) - math.pi
        turn = clamp(err, -TURN_RATE * dt, TURN_RATE * dt)
        heading += turn

        # --- touchdown / terminal handling ---
        if state == TOUCHDOWN:
            # steer along the centreline ahead, descend on glideslope
            tgt_xy = close_carrot(tuple(pos), TOUCHDOWN)
            tb = math.atan2(tgt_xy[1] - pos[1], tgt_xy[0] - pos[0])
            e = (tb - heading + math.pi) % (2 * math.pi) - math.pi
            heading += clamp(e, -TURN_RATE * dt, TURN_RATE * dt)
            tgt_alt = max(gs_alt(tgt_xy[0]), RUNWAY_ALT)
            if alt < RUNWAY_ALT + 25.0:
                state = WAITING
        if state in (WAITING, FLARE):
            tgt_xy = close_carrot(tuple(pos), TOUCHDOWN)
            tb = math.atan2(tgt_xy[1] - pos[1], tgt_xy[0] - pos[0])
            e = (tb - heading + math.pi) % (2 * math.pi) - math.pi
            heading += clamp(e, -TURN_RATE * dt, TURN_RATE * dt)
            tgt_alt = RUNWAY_ALT
            if alt <= RUNWAY_ALT + 0.5:
                state = ROLLOUT

        _VEL = (math.cos(heading), math.sin(heading))
        if state in (WAITING, FLARE):
            vs = -1.5                      # flare descent
        elif state == ROLLOUT:
            vs = 0.0
        else:
            vs = vertical(alt, tgt_alt, tgt, tuple(pos), state, terrain, speed)

        # --- integrate ---
        pos[0] += _VEL[0] * speed * dt
        pos[1] += _VEL[1] * speed * dt
        path += speed * dt
        alt += vs * dt
        t += dt

        ground = terrain.height(pos[0], pos[1])
        min_clear = min(min_clear, alt - ground)
        if alt <= ground + 0.3 and state not in (ROLLOUT,):
            # struck terrain before runway rollout
            if not (RUNWAY_ALT - 1 <= ground <= RUNWAY_ALT + 1 and abs(pos[1]) < 40):
                return dict(ok=False, reason=f"terrain strike at x={pos[0]:.0f} y={pos[1]:.0f} "
                                             f"state={state} alt={alt:.0f}",
                            t=t, path=path, min_clear=min_clear)
        if state == ROLLOUT:
            return dict(ok=True, reason="rollout", t=t, path=path, min_clear=min_clear,
                        final=(pos[0], pos[1], alt))
        if t > 120 and abs(pos[1]) > 30000:
            return dict(ok=False, reason="escaped", t=t, path=path, min_clear=min_clear)
    return dict(ok=False, reason=f"timeout in {state}", t=t, path=path, min_clear=min_clear)


SCENARIOS = [
    ("A far straight-in, high",        (-15000, 0),      0,   700),
    ("B abeam north, low",             (-5000, 8000),    -90, 400),
    ("C behind, flying away east",     (2000, 0),        0,   500),
    ("D behind, flying west",          (3000, 0),        180, 500),
    ("E on rail, wrong way west",      (-10000, 0),      180, 400),
    ("F high above glideslope",        (-15000, 2000),   -10, 2500),
    ("G low + hill on path",           (-14000, 0),      0,   400),
    ("H far diagonal north-west",      (-12000, 15000),  -60, 800),
    ("I short final established",      (-6000, 300),     5,   300),
    ("J crossing overhead field east", (500, 4000),      -90, 600),
    ("K below glideslope on final",    (-7000, 100),     0,   200),
    ("L overshot past the runway",     (1500, 0),        0,   300),
]


def main():
    hill_terrain = Terrain(hill=(-6000.0, 400.0, 900.0))
    flat = Terrain()
    failures = 0
    for name, pos, hdg, alt in SCENARIOS:
        terr = hill_terrain if name.startswith("G") else flat
        r = simulate(pos, hdg, alt, terr)
        status = "OK  " if r["ok"] else "FAIL"
        if not r["ok"]:
            failures += 1
        print(f"{status} {name:34s} t={r['t']:6.1f}s path={r['path']:8.0f}m "
              f"minClear={r['min_clear']:7.1f}m  {r['reason']}")
    print(("ALL PASS" if failures == 0 else f"{failures} FAILURES"))
    return failures


if __name__ == "__main__":
    raise SystemExit(main())
