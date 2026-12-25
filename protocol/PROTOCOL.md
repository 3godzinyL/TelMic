# PROTOCOL.md — Telefon jako mikrofon (TelMic)

Wersja protokołu: **1**.  Ostatnia aktualizacja: grudzień 2026.
Język: polski (UI/instrukcje). Ten plik jest wspólny dla Androida i Windowsa.

---

## 0. Słownik
- **PC** — komputer z Windows 10/11, pełni rolę *serwera* (TLS, mDNS, odbiornik audio).
- **Telefon** — Android, pełni rolę *klienta* (nagrywa, wysyła audio).
- **Sesja** — połączenie sterujące TCP+TLS plus (opcjonalnie) strumień audio UDP/TCP.
- **Parowanie** — jednorazowe ustanowienie wspólnego sekretu (ECDH P-256) + przypięcie certyfikatu PC.

## 1. Konfiguracja sieciowa (stałe)
| Element | Wartość |
|---|---|
| TCP sterujące (TLS) | port `52341` |
| UDP audio | port `52342` |
| mDNS | typ `_telmic._tcp`, nazwa `_telmic._tcp.local` |
| Pętla lokalna (kabel/adb) | `127.0.0.1` (nie wymaga `ACCESS_LOCAL_NETWORK`) |
| Częstotliwość | 48000 Hz, mono, 16 bit (PCM przed kompresją) |
| Rama Opus | 20 ms = **960 próbek** |
| Domyślny bitrate Opus | 32 kb/s (opcja 64 kb/s) |

Kolejność prób połączenia na telefonie: **kabel** (timeout ~1,5 s) → **ostatni znany adres**
→ **mDNS**. Ponawianie z rosnącymi odstępami: 1 s, 2 s, 4 s, 8 s, 15 s (cap).

## 2. Magiczne znaczniki (little-endian wszędzie)
- Kontrola: `TELM` = `0x54 0x45 0x4C 0x4D`
- Audio:   `TELA` = `0x54 0x45 0x4C 0x41`

## 3. Rama kontrolna (TCP, po nawiązaniu TLS)
Długość nagłówka: **38 bajtów**, potem ciało JSON (UTF-8). Ramkowanie z długością.

```
offset 0  : uint8[4]  magic = "TELM"
offset 4  : uint8     proto_version            (=1)
offset 5  : uint8     message_type             (patrz §4)
offset 6  : uint8[16] session_id               (losowy UUID binarnie)
offset 22 : uint32    seq                      (licznik wiadomości, rośnie)
offset 26 : uint64    timestamp_ms             (czas nadawcy, epoch ms)
offset 34 : uint32    body_length
offset 38 : uint8[body_length] body            (JSON)
```
AAD szyfrowania TLS to cały strumień; rama leci wewnątrz tunelu TLS (serwer ma cert pinning).

### Typy wiadomości (`message_type`)
| nr | nazwa | kierunek | cel |
|---|---|---|---|
| 1 | HELLO | obustronnie | możliwości, `name`, `paired` (bool), `proto_min/max` |
| 2 | AUTH | telefon→PC | dowód posiadania sekretu: `hmac(session_id, shared_secret)` |
| 3 | PAIR_CODE | PC→telefon | `code` (6 cyfr) generowany przez PC; pokazywany na obu ekranach |
| 4 | PAIR_CONFIRM | telefon→PC | `code` + klucz publiczny ECDH (`pub`) |
| 5 | PAIR_RESULT | PC→telefon | `ok` (bool) + klucz publiczny ECDH PC (`pub`) |
| 6 | CONFIG | PC→telefon | `sample_rate`, `frame_ms`, `bitrate`, `profile`, `transport`(udp/tcp), `audio_port`, `session_salt` |
| 7 | START | PC→telefon | „zacznij nagrywać” (oszczędzanie baterii) |
| 8 | STOP | PC→telefon | „przestań nagrywać” (po kilku s bezczynności) |
| 9 | STATUS | obustronnie | `muted`, `system_muted` (wyciszony przez system/rozmowę), `battery`, `transport`, `latency_ms` |
| 10 | HEARTBEAT | obustronnie | puste ciało; rzadko (np. 15 s) w czuwaniu |
| 11 | BYE | obustronnie | zamyka sesję |
| 12 | ERROR | obustronnie | `code`, `message` (po ludzku, np. „Sieć oznaczona jako publiczna”) |

## 4. Pakiet audio (UDP, AES-GCM 128)
Długość nagłówka: **45 bajtów** + szyfrogram + 16-bajtowy tag GCM.

```
offset 0  : uint8[4]  magic = "TELA"
offset 4  : uint8[16] session_id
offset 20 : uint32    seq                (licznik pakietu, rts, rośnie w sesji)
offset 24 : uint64    rtp_ts             (próbki od startu sesji @48000; +960/ramę)
offset 32 : uint8     flags              (bit0 = DTX-cisza, bit1 = zarezerwowany)
offset 33 : uint8[12] nonce              (AES-GCM: [0:8]=session_salt, [8:12]=seq low32)
offset 45 : uint8[]   ciphertext         = AES-GCM-Encrypt(key, nonce,
                                          plaintext = rama Opus,
                                          aad = bajty[0:33])
```
- **Klucz AES** = `HKDF-SHA256(IKM=shared_secret, salt=session_salt, info="telmic-audio-v1", L=16)` (standard RFC 5869: Extract z solą, potem Expand).
- **Nonce nigdy się nie powtarza**: `salt` zmienia się na każdą sesję, `seq` jest ściśle rosnący w sesji.
- **AAD** = pierwsze 33 bajty nagłówka (magic+sid+seq+rtp_ts+flags). Nonce jest publiczny, nie wchodzi w AAD.

### Rozróżnienie: utracony pakiet vs cisza DTX
- **Utracony pakiet** = brak pakietu o danym `seq` (dziura w numeracji) → odtwarzacz używa PLC
  (`opus_decode(loss=1)`) i FEC z następnego pakietu (Opus in-band FEC).
- **Cisza DTX** = odebrany pakiet z `flags.bit0=1` → kamera zegara przesuwa się o 960, ale
  wyprowadzamy ciszę (lub karmimy dekoder małą ramą DTX). To **nie** jest utrata.

### Powrót do TCP (gdy UDP zablokowane)
PC wysyła `CONFIG{transport:"tcp"}`. Telefon wysyła pakiety audio jako:
`[uint32 length][audio_packet_bytes]` po tym samym TLS (lub osobnym TCP audio).
Parser `AudioPacket` jest niezależny od transportu — te same bajty.

## 5. Parowanie (jeden raz)
1. Telefon (niesparowany) łączy się TLS z PC, wysyła `HELLO{paired:false}`.
2. PC generuje 6-cyfrowy `code`, wysyła `PAIR_CODE{code}` i pokazuje go na ekranie PC.
   Telefon pokazuje ten sam kod na ekranie.
3. Użytkownik sprawdza zgodność i klika **„Sparuj”** (na telefonie; opcjonalnie na PC).
4. Telefon wysyła `PAIR_CONFIRM{code, pub=JEJ_PUB}`; PC sprawdza `code`, a następnie obie strony
   wykonują **ECDH P-256** na wymienionych kluczach publicznych → `shared_secret`.
5. PC wysyła `PAIR_RESULT{ok:true, pub=PC_PUB}`. Sekret zostaje zapisany:
   **Android Keystore** (telefon) i **DPAPI** (PC). Certyfikat PC zostaje przypięty na telefonie.
7. Potem: telefon łączy się, wysyła `HELLO{paired:true}` i od razu `AUTH{hmac(session_id, shared_secret)}`;
   PC weryfikuje HMAC i wysyła `CONFIG` → strumień dozwolony. **Niesparowane urządzenie nie może ani słuchać, ani wysyłać.**

### Kod QR (rezerwowa droga łączenia)
Aplikacja PC pokazuje kod QR z tekstem:
`telmic://connect?ip=<adres_IP_PC>&port=52341&fp=<odcisk_SHA256_cert_hex>`
Telefon po zeskanowaniu zapisuje adres jako ręczny cel połączenia i — jeśli obecny —
przypina odcisk certyfikatu PC z kodu QR (bezpieczny punkt startu przypinania).
Akceptowany jest też sam adres IPv4 jako treść kodu.

Bezpieczeństwo: brak kont, chmury i telemetrii. TLS bez wymuszania 1.3 (Schannel Win10).
Audio UDP tylko AES-GCM (ChaCha20-Poly1305 nieobsługiwane na Win10 przez .NET).

## 6. Maszyna stanów połączenia (telefon)
```
Idle ─▶ Discovering ─▶ Connecting ─▶ Authenticating ─▶ Paired/WaitingPair
   ▲                                                                 │
   │                                            Streaming ◀──────────┘
   │                                                 │
   └──────────────── Reconnecting ◀── (błąd/strata) ─┘
                                    │
                                  Error (z ludzkim opisem)
```
- **Auto**: kabel → Wi-Fi bez udziału użytkownika (wypięcie kabla przełącza w ~3 s).
- Stany są pokazywane w interfejsie (kolor + tekst).

## 7. Wektory testowe
Pliki w `protocol/test_vectors/` wygenerowane przez `protocol/reference/`:
- `control_frame.json` — przykładowa rama `HELLO` + wynik hex (do walidacji implementacji).
- `audio_packet.json` — przykładowy pakiet audio z znanym kluczem (hex + odszyfrowany Opus).
- `keys.json` — przykładowy `shared_secret` i `session_salt` (TYLKO do testów, nie używać w produkcji).

Uruchomienie testów referencji: `cd protocol/reference && python -m pytest -q`.
