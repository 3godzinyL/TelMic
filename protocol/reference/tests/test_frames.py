import os
import struct

import pytest

from telmic import frames, crypto
from telmic.frames import encode_control, decode_control, encode_audio_packet, decode_audio_packet
from telmic.crypto import (gen_keypair, public_bytes, public_from_bytes, ecdh_shared,
                           derive_audio_key, auth_hmac, AudioCipher, make_session)


def test_control_roundtrip():
    sid = os.urandom(16)
    b = encode_control(sid, 7, 1_700_000_000_123, 1, {"name": "PC", "paired": False})
    d = decode_control(b)
    assert d["session_id"] == sid
    assert d["seq"] == 7
    assert d["mtype"] == 1
    assert d["body"] == {"name": "PC", "paired": False}


def test_control_bad_magic():
    with pytest.raises(frames.FrameError):
        decode_control(b"XXXX" + b"\x00" * 34)


def test_audio_roundtrip_aesgcm():
    sid, salt = make_session()
    key = derive_audio_key(os.urandom(32), salt)
    cipher = AudioCipher(key, salt)
    opus = bytes(range(40))  # synthetic opus frame
    pkt = cipher.encrypt(sid, seq=5, rtp_ts=960 * 5, flags=0, opus_frame=opus)
    dec, seq, rtp, flags = cipher.decrypt(pkt)
    assert dec == opus
    assert seq == 5 and rtp == 960 * 5 and flags == 0


def test_audio_nonce_unique_per_seq():
    sid, salt = make_session()
    key = derive_audio_key(os.urandom(32), salt)
    cipher = AudioCipher(key, salt)
    p1 = cipher.encrypt(sid, 1, 960, 0, b"a" * 20)
    p2 = cipher.encrypt(sid, 2, 1920, 0, b"a" * 20)
    # nonce is bytes [33:45]
    assert p1[33:45] != p2[33:45]
    # AAD is first 33 bytes and is part of header
    assert decode_audio_packet(p1)["aad"] == p1[:33]


def test_audio_tamper_detected():
    sid, salt = make_session()
    key = derive_audio_key(os.urandom(32), salt)
    cipher = AudioCipher(key, salt)
    pkt = bytearray(cipher.encrypt(sid, 1, 960, 0, b"hello opus"))
    pkt[-1] ^= 0xFF  # flip a tag byte
    with pytest.raises(Exception):
        cipher.decrypt(bytes(pkt))
