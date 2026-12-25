"""Cryptography for TelMic: pairing (ECDH), key derivation, auth HMAC,
and per-session AES-GCM audio transport.

Mirrors what the Android (AndroidKeyStore + Conscrypt/BC) and Windows
(DPAPI + .NET AesGcm) sides do. The byte layouts are platform-independent.
"""
import hashlib
import hmac
import os
import struct

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.kdf.hkdf import HKDF
from cryptography.hazmat.primitives.ciphers.aead import AESGCM

from . import MAGIC_AUDIO
from .frames import AUDIO_AAD_LEN


def gen_keypair():
    """Return (private_key, public_key) for ECDH P-256 pairing."""
    priv = ec.generate_private_key(ec.SECP256R1())
    return priv, priv.public_key()


def public_bytes(pub) -> bytes:
    return pub.public_bytes(
        encoding=serialization.Encoding.X962,
        format=serialization.PublicFormat.UncompressedPoint,
    )


def public_from_bytes(b: bytes):
    return ec.EllipticCurvePublicKey.from_encoded_point(ec.SECP256R1(), b)


def ecdh_shared(priv, peer_pub) -> bytes:
    return priv.exchange(ec.ECDH(), peer_pub)


def derive_audio_key(shared_secret: bytes, session_salt: bytes) -> bytes:
    """AES-128 key = HKDF-SHA256(shared_secret, salt=session_salt, info)."""
    hkdf = HKDF(algorithm=hashes.SHA256(), length=16, salt=session_salt,
                info=b"telmic-audio-v1")
    return hkdf.derive(shared_secret)


def auth_hmac(session_id: bytes, shared_secret: bytes) -> bytes:
    """Proof of possession of the shared secret, sent in AUTH."""
    return hmac.new(shared_secret, session_id, hashlib.sha256).digest()


class AudioCipher:
    """AES-GCM 128 wrapper for audio packets.

    Nonce = 8-byte session salt || 4-byte packet-seq (low 32 bits). Because the
    key is per-session and the seq is strictly monotonic, the nonce never repeats.
    AAD = the first 33 bytes of the packet header.
    """

    def __init__(self, key: bytes, session_salt: bytes):
        if len(key) != 16:
            raise ValueError("AES key must be 16 bytes")
        if len(session_salt) != 8:
            raise ValueError("session salt must be 8 bytes")
        self.key = key
        self.salt = session_salt
        self._aes = AESGCM(key)

    def encrypt(self, session_id: bytes, seq: int, rtp_ts: int, flags: int,
                opus_frame: bytes) -> bytes:
        seq32 = seq & 0xFFFFFFFF
        nonce = self.salt + struct.pack("<I", seq32)
        header = struct.pack("<4s16sIQB", MAGIC_AUDIO, session_id, seq32,
                             int(rtp_ts), flags & 0xFF)
        aad = header[:AUDIO_AAD_LEN]
        ct = self._aes.encrypt(nonce, opus_frame, aad)
        return header + nonce + ct

    def decrypt(self, packet: bytes) -> tuple:
        from .frames import decode_audio_packet
        p = decode_audio_packet(packet)
        opus = self._aes.decrypt(p["nonce"], p["ciphertext"], p["aad"])
        return opus, p["seq"], p["rtp_ts"], p["flags"]


def make_session() -> tuple:
    """Helper for tests: (session_id, session_salt)."""
    return os.urandom(16), os.urandom(8)
