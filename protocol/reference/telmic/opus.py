"""Optional Opus wrapper used by the fake-phone CLI and the round-trip tests.

Requires ``opuslib`` (pip install opuslib -- it bundles a prebuilt libopus).
Not needed by the jitter/drift unit tests.
"""
try:
    import opuslib
    HAVE_OPUS = True
except Exception:  # pragma: no cover
    HAVE_OPUS = False

from . import FRAME_SAMPLES, SAMPLE_RATE


class OpusCoder:
    def __init__(self, sample_rate=SAMPLE_RATE, channels=1, frame_ms=20,
                 bitrate=32000, complexity=5):
        if not HAVE_OPUS:
            raise RuntimeError("opuslib not available: run `pip install opuslib`")
        self.frame_samples = sample_rate * frame_ms // 1000
        self.enc = opuslib.Encoder(sample_rate, channels, "voip")
        self.enc.bitrate = bitrate
        self.enc.complexity = complexity
        self.enc.inband_fec = True
        self.enc.dtx = True
        self.dec = opuslib.Decoder(sample_rate, channels)

    def encode(self, pcm_bytes):
        # request in-band FEC so the *next* packet can repair a loss
        return self.enc.encode(pcm_bytes, self.frame_samples, encode_fec=True)

    def decode(self, data, lost=False, use_fec=False):
        return self.dec.decode(data, self.frame_samples, lost, decode_fec=use_fec)
