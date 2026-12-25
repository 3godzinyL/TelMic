import pytest

from telmic.jitter import DriftController


def test_controller_converges_to_inverse_drift():
    # phone 200 ppm faster
    d = 200e-6
    ctrl = DriftController()
    prod_interval_ms = 20.0 / (1 + d)
    prev = None
    for i in range(5000):
        t_ms = i * prod_interval_ms
        arrival = t_ms / 1000.0 * 48000
        ctrl.update(arrival)
    expected_ratio = 1.0 / (1.0 + d)
    assert abs(ctrl.ratio - expected_ratio) < 1e-4, ctrl.ratio


def _simulate(drift_ppm, use_controller, hours=2.0, cap=20.0):
    sr = 48000
    d = drift_ppm / 1e6
    prod_interval_ms = 20.0 / (1 + d)
    total_ms = hours * 3600 * 1000
    ctrl = DriftController() if use_controller else None
    ratio = 1.0
    ring = cap / 2.0
    min_lvl = max_lvl = ring
    t = 0.0
    next_prod = 0.0
    next_cons = 20.0
    overflow = underflow = False
    while t < total_ms:
        if next_prod <= next_cons:
            t = next_prod
            arrival = t / 1000.0 * sr
            if ctrl:
                ratio = ctrl.update(arrival)
            ring += 1.0
            next_prod += prod_interval_ms
        else:
            t = next_cons
            ring -= (1.0 / ratio) if ctrl else 1.0
            next_cons += 20.0
        min_lvl = min(min_lvl, ring)
        max_lvl = max(max_lvl, ring)
        if ring < -0.001:
            underflow = True
            break
        if ring > cap + 0.001:
            overflow = True
            break
    return dict(ring=ring, min=min_lvl, max=max_lvl,
                overflow=overflow, underflow=underflow, ratio=ratio)


def test_without_compensation_overflows():
    r = _simulate(300, use_controller=False, hours=2.0)
    assert r["overflow"], r


def test_with_compensation_stays_bounded_2h():
    for ppm in (100, 300, -150):
        r = _simulate(ppm, use_controller=True, hours=2.0)
        assert not r["overflow"], (ppm, r)
        assert not r["underflow"], (ppm, r)
        # final ring should remain near capacity/2 (did not drift away)
        assert 1.0 <= r["ring"] <= 19.0, (ppm, r)
