import pytest

from telmic.jitter import JitterBuffer, Frame


def _stream(jb, delays_ms, start_local=0, step_ms=20, drain=True):
    """Feed frames with per-frame one-way delay and pull at local_now."""
    out = []
    local = start_local
    for i, dms in enumerate(delays_ms):
        rtp = i * 960
        arrival = start_local + i * step_ms * 48 + int(dms / 1000.0 * 48000)
        jb.push(rtp, (b"x" * 20), 0, arrival)
        local += step_ms * 48
        out.extend(jb.tick(local))
    # The renderer keeps pulling; drain any frames that are merely not yet due.
    if drain:
        last_rtp = (len(delays_ms) - 1) * 960
        safety = jb.max_delay + 10 * 960
        while jb.buffered() or (jb.next_rtp is not None and jb.next_rtp <= last_rtp + safety):
            local += step_ms * 48
            before = len(out)
            out.extend(jb.tick(local))
            if len(out) == before and jb.buffered() == 0:
                break
    return out


def test_constant_delay_within_target_no_plc():
    jb = JitterBuffer(start_delay_ms=60, max_delay_ms=200)
    # constant 50 ms one-way delay, perfectly regular
    delays = [50] * 2000
    out = _stream(jb, delays)
    # every frame played, in order, no PLC
    ok = [f for f in out if f.status == "ok"]
    assert len(ok) == 2000, len(ok)
    assert jb.plc_count == 0
    # latency should be bounded well under max (200 ms)
    assert jb.target <= 200 / 1000.0 * 48000 + 1


def test_reorder_within_window():
    jb = JitterBuffer(start_delay_ms=80, max_delay_ms=200)
    local = 0
    # produce frames 0..19 but deliver in a shuffled order; delays ~90 ms
    order = [3, 1, 0, 2, 4, 6, 5, 7, 9, 8, 11, 10, 12, 14, 13, 15, 17, 16, 18, 19]
    for slot, idx in enumerate(order):
        rtp = idx * 960
        arrival = int(90 / 1000.0 * 48000) + slot * 20 * 48
        jb.push(rtp, bytes([idx]), 0, arrival)
    # pull over time, stopping once all 20 frames are played
    local = 0
    played = []
    for _ in range(400):
        local += 20 * 48
        for f in jb.tick(local):
            if f.status == "ok":
                played.append(f.data[0])
        if len(played) == 20:
            break
    assert played == list(range(20)), played
    assert jb.plc_count == 0


def test_loss_triggers_plc_and_fec():
    jb = JitterBuffer(start_delay_ms=80, max_delay_ms=200)
    local = 0
    dropped = set()
    out = []
    for i in range(600):
        if i % 37 == 13:       # drop some frames
            dropped.add(i)
            continue
        rtp = i * 960
        arrival = int(80 / 1000.0 * 48000) + i * 20 * 48
        jb.push(rtp, bytes([i & 0xFF]), 0, arrival)
        local += 20 * 48
        out.extend(jb.tick(local))
    plc = [f for f in out if f.status == "plc"]
    assert len(plc) == len(dropped), (len(plc), len(dropped))
    # the very last dropped frame (if at the tail) has no later packet for FEC
    assert jb.fec_count >= len(dropped) - 1


def test_2h_steady_no_underflow_no_overflow():
    jb = JitterBuffer(start_delay_ms=60, max_delay_ms=200)
    local = 0
    max_buffered = 0
    hours = 2
    n = hours * 3600 * (1000 // 20)  # 20 ms frames
    for i in range(n):
        rtp = i * 960
        # 70 ms base delay + +-8 ms jitter
        import random
        dms = 70 + random.uniform(-8, 8)
        arrival = int(dms / 1000.0 * 48000) + i * 20 * 48
        jb.push(rtp, b"z" * 20, 0, arrival)
        local += 20 * 48
        jb.tick(local)
        max_buffered = max(max_buffered, jb.buffered())
    assert jb.plc_count == 0, jb.plc_count
    assert jb.underflow == 0
    assert max_buffered < 200  # buffer never explodes


def test_dtx_marker_counted():
    jb = JitterBuffer(start_delay_ms=40, max_delay_ms=200)
    local = 0
    for i in range(200):
        rtp = i * 960
        flags = 0x01 if i % 10 == 0 else 0
        arrival = int(40 / 1000.0 * 48000) + i * 20 * 48
        jb.push(rtp, b"" if flags else b"x" * 20, flags, arrival)
        local += 20 * 48
        jb.tick(local)
    assert jb.dtx_count == 20
