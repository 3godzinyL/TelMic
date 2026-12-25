"""Generate protocol/test_vectors/*.json used to validate the Kotlin and C#
implementations against this reference. Run: python generate_vectors.py
"""
import json
import os

from telmic.crypto import derive_audio_key, AudioCipher, make_session, auth_hmac
from telmic.frames import encode_control, encode_audio_packet, decode_audio_packet
from telmic import MT_HELLO

OUT = os.path.join(os.path.dirname(__file__), "..", "test_vectors")


def hexb(b):
    return b.hex()


def main():
    os.makedirs(OUT, exist_ok=True)

    # ---- shared keys (TEST ONLY -- never use these in production) ----
    sid, salt = make_session()
    shared = bytes(range(32))              # deterministic for reproducibility
    audio_key = derive_audio_key(shared, salt)
    keys = {
        "note": "TEST ONLY -- do not ship. Used to validate decoder implementations.",
        "session_id_hex": hexb(sid),
        "session_salt_hex": hexb(salt),
        "shared_secret_hex": hexb(shared),
        "audio_key_hex": hexb(audio_key),
        "auth_hmac_hex": hexb(auth_hmac(sid, shared)),
    }
    with open(os.path.join(OUT, "keys.json"), "w") as f:
        json.dump(keys, f, indent=2)

    # ---- control frame (HELLO) ----
    body = {"name": "Mój PC", "paired": False, "proto_min": 1, "proto_max": 1}
    cf = encode_control(sid, 7, 1_700_000_000_000, MT_HELLO, body)
    cf_obj = {
        "description": "HELLO control frame, little-endian, header 38 bytes + JSON body",
        "hex": hexb(cf),
        "session_id_hex": hexb(sid),
        "expected_decoded": {
            "mtype": MT_HELLO, "seq": 7,
            "timestamp_ms": 1_700_000_000_000, "body": body,
        },
    }
    with open(os.path.join(OUT, "control_frame.json"), "w") as f:
        json.dump(cf_obj, f, indent=2)

    # ---- audio packet (encrypted) ----
    cipher = AudioCipher(audio_key, salt)
    opus = bytes([0x78, 0x9C, 0x01, 0x02, 0x03] + list(range(20)))  # synthetic opus
    pkt = cipher.encrypt(sid, seq=9, rtp_ts=960 * 9, flags=0, opus_frame=opus)
    dec = decode_audio_packet(pkt)
    ap_obj = {
        "description": "Audio packet, AES-GCM 128, nonce = salt(8)||seq_low(4), AAD = first 33 bytes",
        "session_id_hex": hexb(sid),
        "session_salt_hex": hexb(salt),
        "audio_key_hex": hexb(audio_key),
        "seq": 9,
        "rtp_ts": 960 * 9,
        "flags": 0,
        "hex": hexb(pkt),
        "nonce_hex": hexb(dec["nonce"]),
        "aad_hex": hexb(dec["aad"]),
        "expected_decrypted_opus_hex": hexb(opus),
    }
    with open(os.path.join(OUT, "audio_packet.json"), "w") as f:
        json.dump(ap_obj, f, indent=2)

    print("wrote:", os.listdir(OUT))


if __name__ == "__main__":
    main()
