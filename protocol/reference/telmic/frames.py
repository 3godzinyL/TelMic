"""Wire-format (de)serialisation for TelMic.

All multi-byte integers are little-endian. Layouts match PROTOCOL.md exactly.
"""
import json
import struct

from . import (
    AUDIO_HEADER_LEN, CONTROL_HEADER_LEN, MAGIC_AUDIO, MAGIC_CONTROL,
    PROTOCOL_VERSION,
)

# Audio-packet field offsets (for clarity / AAD computation)
AUDIO_NONCE_OFF = 33          # nonce starts right after the 33-byte AAD region
AUDIO_AAD_LEN = 33            # magic(4)+sid(16)+seq(4)+rtp_ts(8)+flags(1)
AUDIO_CIPHERTEXT_OFF = AUDIO_HEADER_LEN  # 45

# Control-frame header layout
_CONTROL_FMT = "<4sBB16sIQI"  # magic, version, mtype, sid, seq, ts, bodylen


class FrameError(Exception):
    pass


# ---- Control frame (TCP, inside TLS) ---------------------------------------
def encode_control(session_id: bytes, seq: int, timestamp_ms: int,
                   mtype: int, body: dict) -> bytes:
    if len(session_id) != 16:
        raise FrameError("session_id must be 16 bytes")
    body_b = json.dumps(body, separators=(",", ":"), sort_keys=True).encode("utf-8")
    header = struct.pack(
        _CONTROL_FMT, MAGIC_CONTROL, PROTOCOL_VERSION, mtype, session_id,
        seq & 0xFFFFFFFF, int(timestamp_ms), len(body_b),
    )
    return header + body_b


def decode_control(data: bytes) -> dict:
    if len(data) < CONTROL_HEADER_LEN:
        raise FrameError("control frame too short")
    magic, ver, mtype, sid, seq, ts, blen = struct.unpack(
        _CONTROL_FMT, data[:CONTROL_HEADER_LEN])
    if magic != MAGIC_CONTROL:
        raise FrameError("bad control magic")
    if ver != PROTOCOL_VERSION:
        raise FrameError(f"unsupported protocol version {ver}")
    body = json.loads(data[CONTROL_HEADER_LEN:CONTROL_HEADER_LEN + blen])
    return {
        "magic": magic, "version": ver, "mtype": mtype, "session_id": sid,
        "seq": seq, "timestamp_ms": ts, "body": body,
    }


# ---- Audio packet (UDP, AES-GCM) -------------------------------------------
_AUDIO_FMT = "<4s16sIQB"  # magic, sid, seq, rtp_ts, flags


def encode_audio_packet(session_id: bytes, seq: int, rtp_ts: int, flags: int,
                        nonce: bytes, ciphertext: bytes) -> bytes:
    if len(session_id) != 16:
        raise FrameError("session_id must be 16 bytes")
    if len(nonce) != 12:
        raise FrameError("nonce must be 12 bytes")
    header = struct.pack(
        _AUDIO_FMT, MAGIC_AUDIO, session_id, seq & 0xFFFFFFFF, int(rtp_ts), flags & 0xFF)
    return header + nonce + ciphertext


def decode_audio_packet(data: bytes) -> dict:
    if len(data) < AUDIO_HEADER_LEN:
        raise FrameError("audio packet too short")
    magic, sid, seq, rtp_ts, flags = struct.unpack(
        _AUDIO_FMT, data[:AUDIO_AAD_LEN])
    if magic != MAGIC_AUDIO:
        raise FrameError("bad audio magic")
    nonce = data[AUDIO_NONCE_OFF:AUDIO_NONCE_OFF + 12]
    aad = data[:AUDIO_AAD_LEN]
    ciphertext = data[AUDIO_CIPHERTEXT_OFF:]
    return {
        "session_id": sid, "seq": seq, "rtp_ts": rtp_ts, "flags": flags,
        "nonce": nonce, "aad": aad, "ciphertext": ciphertext,
    }
