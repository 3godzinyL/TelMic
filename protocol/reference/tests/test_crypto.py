import os

import pytest

from telmic.crypto import (gen_keypair, public_bytes, public_from_bytes,
                           ecdh_shared, derive_audio_key, auth_hmac, make_session)


def test_ecdh_shared_secret_matches():
    a_priv, a_pub = gen_keypair()
    b_priv, b_pub = gen_keypair()
    sa = ecdh_shared(a_priv, b_pub)
    sb = ecdh_shared(b_priv, a_pub)
    assert sa == sb
    assert len(sa) == 32


def test_pubkey_roundtrip():
    _, pub = gen_keypair()
    b = public_bytes(pub)
    assert public_from_bytes(b).public_numbers() == pub.public_numbers()


def test_derive_audio_key_deterministic_and_distinct():
    sh = os.urandom(32)
    k1 = derive_audio_key(sh, b"salt0001")
    k2 = derive_audio_key(sh, b"salt0001")
    k3 = derive_audio_key(sh, b"salt0002")
    assert k1 == k2
    assert k1 != k3
    assert len(k1) == 16


def test_auth_hmac_changes_with_secret():
    sid = os.urandom(16)
    h1 = auth_hmac(sid, os.urandom(32))
    h2 = auth_hmac(sid, os.urandom(32))
    assert h1 != h2 and len(h1) == 32


def test_session_salt_8_bytes():
    sid, salt = make_session()
    assert len(sid) == 16 and len(salt) == 8
