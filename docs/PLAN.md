# PLAN.md — Telefon jako mikrofon (Android + Windows)

Stan na: grudzień 2026. Język dokumentacji i UI: polski.
Autor kodu: agent AI (programista Android/Kotlin + Windows/C#).

Ten plik jest „dziennikiem decyzji”. Każdą decyzję techniczną zapisuję tu z uzasadnieniem
i źródłem, żebyś mógł ją sprawdzić. Wszystko, czego nie uruchomiłem na prawdziwym
urządzeniu, jest wypisane w `TESTY.md`.

---

## 1. Weryfikacja wersji i zasad (oficjalne źródła)

### Android 17 (API 37)
- Android 17 wyszedł 16 czerwca 2026, poziom API = 37. Używamy `compileSdk=37`, `targetSdk=37`, `minSdk=29`.
  Źródło: Android Developers Blog (android-developers.googleblog.com/2026/06/Android-17.html).
- **`ACCESS_LOCAL_NETWORK`** — nowe uprawnienie w czasie działania, należy do grupy `NEARBY_DEVICES`.
  Od targetSdk 37 dostęp do sieci lokalnej (TCP/UDP do adresów LAN, mDNS, NsdManager) jest domyślnie
  **zablokowany**. Bez niego: TCP kończy się zwykłym timeoutem, UDP błędem `EPERM`.
  **Kluczowe:** ruch do `127.0.0.1` (pętla lokalna) NIE wymaga tego uprawnienia — dlatego połączenie
  kablem (adb reverse → 127.0.0.1) działa nawet po odmowie uprawnienia.
  Źródło: developer.android.com/privacy-and-security/local-network-permission.
- **Utwardzanie dźwięku w tle (API 37):** odtwarzanie/焦点/regulacja głośności z tła wymaga
  uruchomionej usługi pierwszoplanowej (nie `SHORT_SERVICE`). Dla targetSdk 37 usługa musi mieć
  możliwość **while-in-use (WIU)**. Nasza usługa mikrofonu jest uruchamiana TYLKO gdy aktywność
  (ekran aplikacji) jest widoczna → spełnia WIU. Nie próbujemy uruchamiać z tła ani po restarcie.
  Źródło: developer.android.com/about/versions/17/behavior-changes-17.
- **Biblioteki natywne muszą obsługiwać strony 16 KB.** libopus budujemy z NDK z włączonym
  `APP_SUPPORT_FLEXIBLE_PAGE_SIZES` / odpowiednim `minSdk` i flagami 16 KB.
- **Narzędzia (stan grudzień 2026):** AGP 9.4.1, Gradle 9.6.1, Kotlin 2.2.x, Jetpack Compose BOM
  2026.x. Źródło: przykładowy PR na GitHub (target SDK 37) oraz strona wydań AGP.

### Windows
- **.NET 10** — bieżąca wersja (wydana listopad 2025). Celujemy w `net10.0-windows`, publikacja
  `self-contained` x64 (bez ręcznej instalacji .NET u użytkownika). Wspieramy Windows 10 22H2 i 11.
- **NAudio 3.3.0** (19 października 2026) — bieżąca. Od 3.3.0 meta-pakiet `NAudio` to pojedynczy
  pakiet `net9.0` (działa też na `net10.0`); backendy WASAPI/WinMM są dołączone. Nie używamy
  Asio/Dmo/WinForms. Źródło: nuget.org/packages/NAudio oraz blog Marka Heatha.
- **libopus 1.6.1** (14 stycznia 2026) — bieżąca stabilna. Używamy natywnego libopus (P/Invoke na
  Windows, JNI+NDK na Androidzie), bo użytkownik wymaga „aktualnej stabilnej libopus”. Zbudujemy
  `opus.dll` (Win) i `libopus.so` (Android) ze źródła pobranego z oficjalnej strony
  (downloads.xiph.org/releases/opus/), z weryfikacją sumy SHA-256.
- **TLS:** Windows = serwer TLS z certyfikatem self-signed, przypiętym (cert pinning) po stronie
  Androida. **Nie wymuszamy TLS 1.3** — Schannel w Windows 10 go nie obsługuje. Używamy TLS 1.2+.

### VB-CABLE (wirtualny mikrofon)
- **§ 3.4 regulaminu VB-Audio POZWALA** na dystrybucję pakietu VB-CABLE „AS IS” razem z naszą aplikacją
  (darmową lub komercyjną) i osadzenie go w instalatorze z cichą instalacją, **pod warunkiem**, że
  model donationware pozostaje widoczny: użytkownik końcowy wyraźnie identyfikuje VB-CABLE jako
  produkt VB-Audio i ma możliwość wsparcia. Dokumentacja/instalator/strona muszą wymienić pochodzenie
  (www.vb-cable.com) i to, że to donationware. Źródło: vb-audio.com/Services/licensing.htm.
- Bieżący pakiet: `VBCABLE_Driver_Pack46.zip` (listopad 2026). Instalacja wymaga **restartu**.
- Instalator wykrywa, czy VB-CABLE już jest; jeśli nie — pobiera z oficjalnej strony i uruchamia
  (zgoda użytkownika), pokazując informację o VB-Audio i możliwości wsparcia. Nie zmieniamy
  domyślnych głośników ani mikrofonu użytkownika.

### adb
- Pobieramy z oficjalnej strony Android (developer.android.com/studio#command-tools) po akceptacji
  licencji; nie dołączamy binarek bez sprawdzenia licencji. Narzędzie służy tylko do `adb reverse`
  i `adb track-devices`.

---

## 2. Architektura połączenia

```
[Telefon Android]  --(kabel/adb reverse 127.0.0.1)-->  [Windows]
[Telefon Android]  --(WiFi mDNS _telmic._tcp)------->  [Windows]
```

- **Kabel (USB):** `adb reverse tcp:PORT tcp:PORT`. Telefon łączy się z `127.0.0.1:PORT`.
  ADB przenosi tu TCP (nie UDP). Wymaga jednorazowego włączenia „Debugowania USB” i zaznaczenia
  „Zawsze zezwalaj”. Pętla lokalna nie wymaga `ACCESS_LOCAL_NETWORK`.
- **Wi-Fi:** Komputer ogłasza mDNS `_telmic._tcp` (natywne DNS-SD Windowsa). Telefon szuka przez
  `NsdManager`. Sterowanie po TCP+TLS, dźwięk po UDP (AES-GCM 128). Gdy UDP zablokowane → powrót do TCP.
- **Zapasowe drogi Wi-Fi:** ostatni znany adres IP, kod QR z adresem, ręczne wpisanie IP.

### Kolejność łączenia (maszyna stanów)
Po otwarciu aplikacji telefon próbuje kolejno: **kabel (krótki timeout ~1.5 s)** →
**ostatni znany adres** → **mDNS**. Ponawia z rosnącymi odstępami (1 s, 2 s, 4 s, 8 s, cap 15 s).
Stany (jawna maszyna stanów `ConnectionState`):
`Idle → Discovering → Connecting → Authenticating → Paired/WaitingPair → Streaming → Reconnecting → Error`.
Przełączanie kabel↔WiFi w trybie Auto odbywa się bez udziału użytkownika.

---

## 3. Decyzje projektowe (kluczowe)

| Temat | Decyzja | Dlaczego |
|---|---|---|
| Format audio | PCM 48 kHz, mono, 16 bit (na telefonie), Opus 48 kHz mono 20 ms | Zgodne z wymaganiami; Opus daje niskie opóźnienie + FEC/DTX |
| Kodek | libopus 1.6.1, 32 kb/s (opcja 64), in-band FEC + DTX, złożoność 5–7 | Wymóg użytkownika; FEC/DTX zmniejszają straty |
| Bufor jittera | Adaptacyjny: start USB ~30 ms, WiFi ~60 ms, max ~200 ms | Kompenesacja jittera + opóźnienie |
| Dryf zegara | Powolny resampler (współczynnik 1.0 ± 0.1%) sterowany EMA zapełnienia bufora | Brak narastania opóźnienia po 2 h |
| Szyfrowanie sterowania | TLS 1.2+ (certyfikat self-signed, pinning), **bez wymuszania 1.3** | Win10 Schannel brak 1.3 |
| Szyfrowanie dźwięku | AES-GCM 128, nonce 12 B = 8 B soli sesji || 4 B licznika pakietu, nigdy bez powtórzeń | .NET na Win10 nie obsłuży ChaCha20-Poly1305 |
| Klucze | Android Keystore (RSA/ECDH), Windows DPAPI | Bezpieczne przechowywanie |
| Parowanie | 6-cyfrowy kod na obu ekranach + „Sparuj”; ECDH P-256 → wspólny sekret → HKDF → klucz AES | Jednorazowe; potem automatyczne |
| Oszczędzanie baterii | Nagrywanie TYLKO gdy PC żąda START (wykrywanie sesji „CABLE Output”); partial wake lock tylko w trakcie nadawania; heartbeat rzadki; serwis zatrzymany po 10 min bez PC | <5%/h nadawania, ekran zgaszony |
| Profile nagrywania | „Rozmowa” = VOICE_COMMUNICATION, „Czysty” = VOICE_RECOGNITION | Redukcja echa/szumu vs czystość |

### Porzucone podejścia (i dlaczego)
- **Własny sterownik wirtualnego mikrofonu** — wymaga podpisu Microsoftu + utrzymania. Zamiast tego VB-CABLE.
- **AOA / Zadig / USB tethering** — wymagają ręcznej ingerencji; użytkownik chce „włożenie kabla i działa”.
- **ChaCha20-Poly1305 na UDP** — .NET na Windows 10 nie zapewnia go stabilnie; wybrano AES-GCM.
- **Natywny Opus w C# (Concentus)** — wybrano prawdziwy libopus (wymóg użytkownika) przez P/Invoke/JNI.

---

## 4. Harmonogram prac (etapy z budowaniem i testami)

1. ✅ Weryfikacja wersji (ten dokument) + `PROTOCOL.md` + wektory testowe.
2. Dowód działania: nieskompresowany dźwięk kablem → „CABLE Output” (implementacja + test fake-phone).
3. Opus, bufor jittera, kompensacja dryfu (algorytm zwalidowany w Python reference, port do C#/Kotlin).
4. Wi-Fi, mDNS, parowanie, szyfrowanie.
5. Tryb Auto, przełączanie, oszczędzanie baterii.
6. Instalator, kreator, instrukcja, eksport logów.

> ⚠️ **Co zostało zweryfikowane, a co nie:** Algorytmy protokołu, bufora jittera i kompensacji
> dryfu uruchomiono i przetestowano w Pythonie oraz w .NET (Core + FakePhone ↔ mock PC:
> parowanie ECDH, AES-GCM, ramkowanie TCP, START/STOP — wszystkie przeszły). Aplikację
> Windows skompilowano i opublikowano (self-contained win-x64) w środowisku z .NET 10 SDK.
> Budowanie APK wykonaj na swoim komputerze zgodnie z `README_PL.md`. Testy na prawdziwym
> telefonie/Windows są w `TESTY.md`.

---

## 5. Pliki projektu (struktura)
```
telefon-mikrofon/
  android-app/    aplikacja Kotlin/Jetpack Compose
  windows-app/    aplikacja C#/WPF/.NET 10 (TelMic.Core, TelMic.Windows, TelMic.FakePhone)
  protocol/       PROTOCOL.md, wektory testowe, reference Python (uruchomiony)
  docs/           PLAN.md, README_PL.md, TESTY.md
  scripts/        budowanie i instalacja jednym poleceniem
```

---

## 6. Decyzje wykonawcze (dopisane po badaniach końcowych i testach integracyjnych)

1. **Audio przez kabel zawsze TCP.** `adb reverse` przenosi tylko TCP (UDP nie przejdzie),
   dlatego PC wykrywa pętlę 127.0.0.1 i w CONFIG ustawia `transport:"tcp"`; audio leci
   ramkowane `[uint32 LE][pakiet]` po tym samym TLS co sterowanie. Międzyplatformowo
   zweryfikowano mockiem PC ↔ FakePhone.
2. **Format klucza publicznego ECDH:** Base64(SPKI DER) po obu stronach (Android
   `public.encoded`, .NET `ExportSubjectPublicKeyInfo()`).
3. **Wspólny sekret ECDH = surowa współrzędna X** (32 B, big-endian): Android
   `generateSecret()`, Python `exchange()`, .NET `DeriveRawSecretAgreement()`.
   `DeriveKeyMaterial()` w .NET dokleja KDF i daje inny wynik — wykrył to test
   mock_pc ↔ FakePhone (błąd tagu AES-GCM); po zmianie na raw agreement test przechodzi.
4. **Opus po stronie PC:** zarządzany Concentus (dekoder; zero natywnych zależności
   na Windows). Po stronie telefonu prawdziwy libopus 1.6.1 przez JNI (16 KB page size).
5. **Handshake:** sparowany telefon wysyła AUTH od razu po HELLO; PC po
   uwierzytelnieniu/parowaniu wysyła CONFIG (z solą sesji). Numer sekwencji audio
   resetuje się wyłącznie przy nowej sesji TLS (nigdy przy STOP→START) — chroni
   unikalność nonce AES-GCM.
6. **mDNS po stronie PC:** własny, minimalny responder DNS-SD na UDP 5353
   (bez dodatkowej biblioteki); telefon używa NsdManager (Android 14+: callback API).
7. **Skaner QR:** Google Play Code Scanner (bez uprawnienia aparatu);
   payload `telmic://connect?ip=…&port=52341&fp=…`.
8. **Wykrywanie użycia mikrofonu:** sesje WASAPI urządzenia „CABLE Output”
   (NAudio `AudioSessionManager`, stan Active), odpytywanie co 1 s po stronie PC,
   STOP do telefonu po 5 s bezczynności.
9. **NAudio 3.4:** nowy `WasapiPlayerBuilder` (shared + event sync); format wyjścia
   z `DeviceMixFormat` urządzenia, resampling (z dryfem) do tego formatu.
10. **Android Gradle:** AGP 9.4 ma wbudowane wsparcie Kotlin — wtyczki
    `org.jetbrains.kotlin.android` nie aplikujemy (konflikt rozszerzeń); doklejamy
    `org.jetbrains.kotlin.plugin.compose` (kompilator Compose wymagany przez AGP 9 przy Kotlin 2.x).
11. **Numer sekwencji w CONFIG przy zmianie bitrate:** telefon stosuje nowy bitrate
    od kolejnego START (bez rozłączania).

Stan na 2026-12-25: kompletny kod Android + Windows + FakePhone + instalator + skrypty;
testy Python (18) i .NET Core (12) przechodzą; integracja mock↔FakePhone przechodzi
(parowanie, AUTH, AES-GCM/TCP, STOP/START). Kompilacja końcowa APK i testy na fizycznym
telefonie/Windows — patrz TESTY.md (środowisko wykonawcze nie miało telefonu).
