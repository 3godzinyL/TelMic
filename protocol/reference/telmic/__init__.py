"""TelMic protocol reference implementation (Python).

This is the single source of truth for the wire format, encryption and the
jitter-buffer / clock-drift algorithms. The Android (Kotlin) and Windows (C#)
ports mirror these exact byte layouts and the same math.

Run the tests:  cd protocol/reference && python -m pytest -q
"""

PROTOCOL_VERSION = 1

MAGIC_CONTROL = b"TELM"   # TCP control (inside TLS)
MAGIC_AUDIO = b"TELA"     # UDP audio (AES-GCM)

CONTROL_PORT = 52341
AUDIO_PORT = 52342
MDNS_TYPE = "_telmic._tcp"

SAMPLE_RATE = 48000
FRAME_SAMPLES = 960        # 20 ms @ 48000 Hz
FRAME_MS = 20

# Message types (control)
MT_HELLO = 1
MT_AUTH = 2
MT_PAIR_CODE = 3
MT_PAIR_CONFIRM = 4
MT_PAIR_RESULT = 5
MT_CONFIG = 6
MT_START = 7
MT_STOP = 8
MT_STATUS = 9
MT_HEARTBEAT = 10
MT_BYE = 11
MT_ERROR = 12

# Audio packet flags
FLAG_DTX = 0x01            # packet is a silence marker (intentional silence)
FLAG_RESERVED = 0x02

# Control-frame header size in bytes
CONTROL_HEADER_LEN = 38
# Audio-packet header size in bytes (before ciphertext)
AUDIO_HEADER_LEN = 45

__all__ = [
    "PROTOCOL_VERSION", "MAGIC_CONTROL", "MAGIC_AUDIO", "CONTROL_PORT",
    "AUDIO_PORT", "MDNS_TYPE", "SAMPLE_RATE", "FRAME_SAMPLES", "FRAME_MS",
    "MT_HELLO", "MT_AUTH", "MT_PAIR_CODE", "MT_PAIR_CONFIRM", "MT_PAIR_RESULT",
    "MT_CONFIG", "MT_START", "MT_STOP", "MT_STATUS", "MT_HEARTBEAT", "MT_BYE",
    "MT_ERROR", "FLAG_DTX", "FLAG_RESERVED", "CONTROL_HEADER_LEN",
    "AUDIO_HEADER_LEN",
]
