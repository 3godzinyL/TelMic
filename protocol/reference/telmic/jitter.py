"""Adaptive jitter buffer and clock-drift compensator.

Two independent, well-understood pieces (modelled separately, combined in the
real Windows app between the network reader and the WASAPI renderer):

* ``JitterBuffer``  -- absorbs network jitter / reordering / loss / DTX. Works in
  "phone-sample" time; assumes the local clock has been drift-corrected by the
  ``DriftController`` before frames reach it (in production the renderer feeds a
  drift-corrected clock, and the resampler ratio from the controller is applied
  to the PCM just before WASAPI).

* ``DriftController`` -- estimates the fractional clock drift between the phone's
  capture clock and the PC's audio clock and returns a resample ratio (output /
  input samples) so a ring buffer between the two stays centred over hours.

Both are deterministic and unit-tested in ``tests/``.
"""
from . import FRAME_SAMPLES, SAMPLE_RATE


class Frame:
    __slots__ = ("rtp_ts", "data", "flags", "status", "fec")

    def __init__(self, rtp_ts, data, flags, status, fec=None):
        self.rtp_ts = rtp_ts
        self.data = data
        self.flags = flags
        self.status = status        # 'ok' | 'plc' | 'dtx'
        self.fec = fec              # opus frame of the next packet (for FEC)


class JitterBuffer:
    def __init__(self, sample_rate=SAMPLE_RATE, min_delay_ms=20,
                 start_delay_ms=60, max_delay_ms=200):
        self.sr = sample_rate
        self.frame = FRAME_SAMPLES
        self.min_delay = int(min_delay_ms / 1000 * sample_rate)
        self.target = int(start_delay_ms / 1000 * sample_rate)
        self.max_delay = int(max_delay_ms / 1000 * sample_rate)
        self.safety = int(20 / 1000 * sample_rate)
        self.buf = {}               # rtp_ts -> (data, flags)
        self.rtp0 = None
        self.arrival0 = None
        self.max_recent_delay = self.target
        self.next_rtp = None
        self.plc_count = 0
        self.fec_count = 0
        self.dtx_count = 0
        self.underflow = 0
        self.target_history = []

    # -- ingress ----------------------------------------------------------
    def push(self, rtp_ts, data, flags, arrival_local):
        if self.rtp0 is None:
            self.rtp0 = rtp_ts
            self.arrival0 = arrival_local
        self.buf[rtp_ts] = (data, flags)
        expected = self.arrival0 + (rtp_ts - self.rtp0)
        delay = arrival_local - expected          # +late / -early, drift-free
        if delay > 0:
            # slow decay toward the observed worst-case positive delay
            self.max_recent_delay = max(
                self.max_recent_delay * 0.999 + delay * 0.001, delay)
        else:
            self.max_recent_delay = max(self.min_delay,
                                       self.max_recent_delay * 0.999)
        desired = min(self.max_delay,
                      max(self.min_delay, self.max_recent_delay + self.safety))
        self.target += (desired - self.target) * 0.1
        self.target_history.append(self.target)

    def playout_time(self, rtp_ts):
        expected = self.arrival0 + (rtp_ts - self.rtp0)
        return expected + self.target

    # -- egress -----------------------------------------------------------
    def _next_buffered(self, after):
        best = None
        for k in self.buf:
            if k > after and (best is None or k < best):
                best = k
        return best

    def tick(self, local_now):
        out = []
        if self.next_rtp is None:
            if not self.buf:
                return out
            self.next_rtp = min(self.buf.keys())
        while True:
            pt = self.playout_time(self.next_rtp)
            if pt > local_now:
                break
            if self.next_rtp in self.buf:
                data, flags = self.buf.pop(self.next_rtp)
                if flags & 0x01:                  # DTX silence marker
                    self.dtx_count += 1
                    out.append(Frame(self.next_rtp, None, flags, "dtx"))
                else:
                    out.append(Frame(self.next_rtp, data, flags, "ok"))
                self.next_rtp += self.frame
            else:
                # missing: lost, or just not arrived yet
                grace = self.target + self.frame * 2
                if (pt + grace) <= local_now or self._has_later():
                    fec_key = self._next_buffered(self.next_rtp)
                    fec = self.buf[fec_key][0] if fec_key is not None else None
                    self.plc_count += 1
                    if fec is not None:
                        self.fec_count += 1
                    out.append(Frame(self.next_rtp, None, 0, "plc", fec))
                    self.next_rtp += self.frame
                else:
                    break
        return out

    def _has_later(self):
        if self.next_rtp is None:
            return bool(self.buf)
        return any(k > self.next_rtp for k in self.buf)

    def buffered(self):
        return len(self.buf)


class DriftController:
    """Estimate fractional clock drift and return a resample ratio.

    Positive drift  => phone clock runs faster than PC  => ratio < 1 (drop a
    tiny fraction of samples). The renderer applies ``ratio`` between this buffer
    and WASAPI. Converges via EMA; clamped to +/-500 ppm for stability.
    """

    def __init__(self, frame=FRAME_SAMPLES, k=0.01,
                 min_r=0.9995, max_r=1.0005):
        self.frame = frame
        self.k = k
        self.min_r = min_r
        self.max_r = max_r
        self.drift = 0.0
        self.ratio = 1.0
        self.prev_arrival = None

    def update(self, arrival_local):
        if self.prev_arrival is None:
            self.prev_arrival = arrival_local
            return self.ratio
        dt = arrival_local - self.prev_arrival
        self.prev_arrival = arrival_local
        if dt <= 0:
            return self.ratio
        # expected dt at nominal rate == frame samples.
        frac = self.frame / dt - 1.0          # >0 when phone faster
        self.drift += self.k * (frac - self.drift)
        self.ratio = max(self.min_r, min(self.max_r, 1.0 / (1.0 + self.drift)))
        return self.ratio
