"""Full encode->encrypt->decrypt->decode round-trip using real Opus.

Skipped automatically when opuslib is not installed
(`pip install opuslib` to enable). This validates the *whole* chain that the
Windows app performs on received audio, without needing a phone.
"""
import os

import pytest

from telmic.crypto import derive_audio_key, AudioCipher, make_session
from telmic.opus import OpusCoder, HAVE_OPUS

pytestmark = pytest.mark.skipif(not HAVE_OPUS, reason="opuslib not installed")


def test_opus_aesgcm_roundtrip():
    sid, salt = make_session()
    key = derive_audio_key(os.urandom(32), salt)
    cipher = AudioCipher(key, salt)
    coder = OpusCoder()

    pcm = (bytearray(960 * 2) for _ in range(0))  # not used directly
    # generate a 200 Hz sine as 16-bit PCM
    import math
    samples = bytearray()
    for i in range(960):
        v = int(0.3 * 32767 * math.sin(2 * math.pi * 200 * i / 48000))
        samples += v.to_bytes(2, "little", signed=True)

    sent = []
    pkts = []
    for seq in range(100):
        opus = coder.encode(bytes(samples))
        pkt = cipher.encrypt(sid, seq, seq * 960, 0, opus)
        pkts.append(pkt)
        sent.append(opus)

    # decrypt + decode (including a simulated loss at seq 50 -> PLC with FEC)
    out = []
    lost = 50
    for seq, pkt in enumerate(pkts):
        if seq == lost:
            out.append(None)  # lost
            continue
        opus, s, r, flags = cipher.decrypt(pkt)
        out.append(opus)

    # decode with loss concealment; use next packet's FEC for the lost one
    pcm_out = []
    for seq in range(100):
        if seq == lost:
            nxt = pkts[seq + 1]
            opus, _, _, _ = cipher.decrypt(nxt)
            pcm_out.append(coder.decode(opus, lost=True, use_fec=True))
        else:
            pcm_out.append(coder.decode(out[seq], lost=False))
    assert len(pcm_out) == 100
    # sanity: decoded frames are non-empty 16-bit PCM
    assert all(len(p) == 960 * 2 for p in pcm_out)
