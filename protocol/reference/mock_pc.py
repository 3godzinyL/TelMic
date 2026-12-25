"""Mock komputera (strona PC) wg protocol/reference — do testów integracyjnych
z TelMic.FakePhone (C#) na dowolnym systemie. Nie jest częścią produktu.

Uruchomienie:  python3 mock_pc.py [--port 52399] [--packets 120]
Po sparowaniu zapisuje sekret testowy w /tmp/telmic-mock-secret.bin (kolejne uruchomienie = ścieżka AUTH).
Wynik kończy się linią: MOCK_PC_WYNIK=PASS ...
"""
import argparse
import base64
import datetime
import json
import os
import socket
import ssl
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from cryptography import x509
from cryptography.x509.oid import NameOID
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.asymmetric import rsa

from telmic import CONTROL_PORT
import telmic
from telmic.frames import encode_control, decode_control, decode_audio_packet
from telmic.crypto import (gen_keypair, public_bytes, public_from_bytes,
                           ecdh_shared, derive_audio_key, auth_hmac, AudioCipher)

SECRET_FILE = "/tmp/telmic-mock-secret.bin"


def make_cert():
    # Stały certyfikat testowy między uruchomieniami (inaczej pinning po stronie klienta słusznie odrzuci).
    if os.path.exists("/tmp/telmic-mock-cert.pem") and os.path.exists("/tmp/telmic-mock-key.pem"):
        return "/tmp/telmic-mock-cert.pem", "/tmp/telmic-mock-key.pem"
    key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
    subject = issuer = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, "TelMic")])
    cert = (
        x509.CertificateBuilder()
        .subject_name(subject).issuer_name(issuer)
        .public_key(key.public_key())
        .serial_number(x509.random_serial_number())
        .not_valid_before(datetime.datetime.now(datetime.timezone.utc) - datetime.timedelta(days=1))
        .not_valid_after(datetime.datetime.now(datetime.timezone.utc) + datetime.timedelta(days=3650))
        .add_extension(x509.SubjectAlternativeName([x509.DNSName("localhost")]), critical=False)
        .sign(key, hashes.SHA256())
    )
    with open("/tmp/telmic-mock-cert.pem", "wb") as f:
        f.write(cert.public_bytes(serialization.Encoding.PEM))
    with open("/tmp/telmic-mock-key.pem", "wb") as f:
        f.write(key.private_bytes(serialization.Encoding.PEM,
                                  serialization.PrivateFormat.PKCS8,
                                  serialization.NoEncryption()))
    return "/tmp/telmic-mock-cert.pem", "/tmp/telmic-mock-key.pem"


class Reader:
    def __init__(self, sock):
        self.sock = sock
        self.buf = bytearray()

    def read_exact(self, n):
        while len(self.buf) < n:
            chunk = self.sock.recv(65536)
            if not chunk:
                raise EOFError("zamknięto połączenie")
            self.buf += chunk
        out = bytes(self.buf[:n])
        del self.buf[:n]
        return out

    def read_frame(self):
        # rozróżnij ramkę sterującą (TELM) od ramkowanego pakietu audio (długość LE)
        prefix = self.read_exact(4)
        if prefix == b"TELM":
            rest = self.read_exact(telmic.CONTROL_HEADER_LEN - 4)
            header = prefix + rest
            import struct
            blen = struct.unpack("<I", header[34:38])[0]
            body = self.read_exact(blen)
            return ("control", decode_control(header + body))
        import struct
        (length,) = struct.unpack("<I", prefix)
        if length < telmic.AUDIO_HEADER_LEN or length > 65536:
            raise ValueError(f"zła długość ramki audio: {length}")
        pkt = self.read_exact(length)
        return ("audio", pkt)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", type=int, default=52399)
    ap.add_argument("--packets", type=int, default=120)
    args = ap.parse_args()

    cert_file, key_file = make_cert()
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.load_cert_chain(cert_file, key_file)
    ctx.minimum_version = ssl.TLSVersion.TLSv1_2

    srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind(("127.0.0.1", args.port))
    srv.listen(1)
    srv.settimeout(30)
    print(f"MOCK_PC nasłuchuje na 127.0.0.1:{args.port} (TLS)", flush=True)
    conn, addr = srv.accept()
    tls = ctx.wrap_socket(conn, server_side=True)
    r = Reader(tls)

    seq = [0]
    def send(mtype, body, sid):
        tls.sendall(encode_control(sid, seq[0], int(time.time() * 1000), mtype, body))
        seq[0] += 1

    kind, hello = r.read_frame()
    assert kind == "control" and hello["mtype"] == telmic.MT_HELLO, (kind, hello)
    sid = hello["session_id"]
    name = hello["body"].get("name", "?")
    paired = hello["body"].get("paired", False)
    print(f"HELLO od: {name} paired={paired}", flush=True)

    shared = None
    if os.path.exists(SECRET_FILE):
        with open(SECRET_FILE, "rb") as f:
            shared = f.read()

    if paired:
        kind, auth = r.read_frame()
        assert kind == "control" and auth["mtype"] == telmic.MT_AUTH, (kind, auth)
        given = base64.b64decode(auth["body"]["hmac"])
        expected = auth_hmac(sid, shared)
        assert given == expected, "HMAC AUTH niezgodny"
        print("AUTH OK (HMAC zgodny)", flush=True)
    else:
        code = "123456"
        send(telmic.MT_PAIR_CODE, {"code": code}, sid)
        print(f"Wysłano PAIR_CODE={code}", flush=True)
        kind, confirm = r.read_frame()
        assert kind == "control" and confirm["mtype"] == telmic.MT_PAIR_CONFIRM, (kind, confirm)
        assert confirm["body"]["code"] == code, "kod parowania niezgodny"
        pub_spki = base64.b64decode(confirm["body"]["pub"])
        peer_pub = serialization.load_der_public_key(pub_spki)
        my_priv, my_pub = gen_keypair()
        shared = ecdh_shared(my_priv, peer_pub)
        with open(SECRET_FILE, "wb") as f:
            f.write(shared)
        my_spki = my_pub.public_bytes(serialization.Encoding.DER,
                                      serialization.PublicFormat.SubjectPublicKeyInfo)
        send(telmic.MT_PAIR_RESULT, {"ok": True, "pub": base64.b64encode(my_spki).decode()}, sid)
        mode = "PAIRING"
        print(f"PAIR_CONFIRM OK, sekret {len(shared)} B; wysyłam PAIR_RESULT (ECDH zgodny, jeśli odszyfruję audio)", flush=True)

    salt = os.urandom(8)
    key = derive_audio_key(shared, salt)
    cipher = AudioCipher(key, salt)
    send(telmic.MT_CONFIG, {
        "sample_rate": 48000, "frame_ms": 20, "bitrate": 32000,
        "transport": "tcp", "audio_port": telmic.AUDIO_PORT,
        "session_salt": base64.b64encode(salt).decode(),
    }, sid)
    print("Wysłano CONFIG transport=tcp", flush=True)

    send(telmic.MT_START, {}, sid)
    received = 0
    nonces = set()
    last_seq = -1
    stopped_once = False
    deadline = time.time() + 60
    while received < args.packets and time.time() < deadline:
        kind, obj = r.read_frame()
        if kind == "control":
            if obj["mtype"] == telmic.MT_HEARTBEAT:
                send(telmic.MT_HEARTBEAT, {}, sid)
            continue
        pkt = decode_audio_packet(obj)
        assert pkt["aad"] == obj[:33]
        nonces.add(pkt["nonce"])
        assert pkt["seq"] > last_seq, f"seq nie rośnie: {pkt['seq']} po {last_seq}"
        last_seq = pkt["seq"]
        opus, s, rtp, flags = cipher.decrypt(obj)  # rzuci, gdy klucz/ECDH niezgodne
        received += 1
        if received == args.packets // 2 and not stopped_once:
            send(telmic.MT_STOP, {}, sid)
            stopped_once = True
            t0 = time.time()
            count_at_stop = received
            # przez ~1 s nie powinno przyjść nic nowego (telefon pauzuje)
            tls.settimeout(1.2)
            try:
                while time.time() - t0 < 1.0:
                    k2, _ = r.read_frame()
                    if k2 == "audio":
                        raise AssertionError("audio po STOP — telefon nie pauzuje")
            except (socket.timeout, TimeoutError):
                pass
            finally:
                tls.settimeout(None)
            print(f"STOP OK (cisza po STOP), wznawiam START; odebrano {count_at_stop}", flush=True)
            send(telmic.MT_START, {}, sid)

    send(telmic.MT_BYE, {}, sid)
    time.sleep(0.3)
    print(f"MOCK_PC_WYNIK=PASS pakietow={received} unikalnych_nonce={len(nonces)} ostatnie_seq={last_seq}", flush=True)
    assert len(nonces) == received, "nonce się powtórzyły!"
    return 0


if __name__ == "__main__":
    sys.exit(main())
