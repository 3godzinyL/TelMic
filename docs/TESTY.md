# TESTY.md — co zweryfikowano automatycznie i lista testów ręcznych

Data stanu: 2026-12-25. Środowisko wykonawcze agenta miało Linux, Python 3.13, .NET 10 SDK,
Android SDK 37/NDK (zainstalowane w trakcie prac) — **nie miało fizycznego telefonu ani Windows**.
Poniżej rozróżniamy uczciwie: ✅ zweryfikowane (uruchomione), ⏳ wymaga Twojego sprzętu.

---

## A. Zweryfikowane automatycznie w tym środowisku

### A1. Referencja protokołu (Python) — ✅ 18 testów przechodzi, 1 pominięty

```
cd protocol/reference && python3 -m pytest -q
→ 18 passed, 1 skipped (test round-trip Opus wymaga opcjonalnego `pip install opuslib`)
```

Pokrycie: ramki kontrolne i pakiety audio (encode/decode, magic, AAD), AES-GCM (round-trip,
unikalność nonce, wykrywanie manipulacji), HKDF/HMAC, ECDH, bufor jittera (stałe opóźnienie,
przestawianie kolejności, straty+PLC/FEC, DTX≠utrata, 2 h symulacji bez przepełnienia),
kompensacja dryfu (bez niej przepełnienie po 2 h; z nią — stabilność dla ±100…300 ppm).

### A2. TelMic.Core (.NET) — ✅ 12 testów przechodzi

```
dotnet test windows-app/tests/TelMic.Core.Tests
→ Passed: 12/12
```

W tym kluczowe: zgodność z wektorami z `protocol/test_vectors` (ramka HELLO, pakiet audio
AES-GCM odszyfrowany identycznie jak w Pythonie, HKDF i HMAC zgodne bajt w bajt),
bufor jittera/dryf (lustro testów Pythona).

### A3. Integracja C# ↔ Python (mock PC) — ✅ przeszła w obie strony parowania

Uruchomiono `protocol/reference/mock_pc.py` (implementacja PC wg referencji Python)
przeciwko prawdziwemu `TelMic.FakePhone` (C#, Concentus):

- parowanie: kod 6-cyfrowy, ECDH P-256 SPKI, zgodny sekret (Python odszyfrował audio
  szyfrowane przez C# kluczem z HKDF) — **to wykryło i naprawiło niezgodność
  `DeriveKeyMaterial` vs surowe X** (patrz PLAN.md pkt 6.3);
- powrót z AUTH (HMAC) po sparowaniu;
- audio TCP ramkowane `[uint32][pakiet]`: 120 pakietów, sekwencje rosnące,
  120 unikalnych nonce, brak powtórek;
- STOP zatrzymuje nadawanie w ~1 s, START wznawia;
- pinning odrzuca zmieniony certyfikat (FakePhone nie połączył się z nowym certyfikatem mocka).

### A4. Kompilacja i publikacja Windows — ✅

- `dotnet build` TelMic.Windows (WPF, net10.0-windows) — kompilacja czysta (0 błędów).
- `dotnet publish -r win-x64 --self-contained` — działa (ok. 175 MB z runtime).
- Uruchomienie wymaga Windows — nie sprawdzono tu działania UI/WASAPI (patrz B).

### A5. Kompilacja Android — ✅ APK zbudowany w tym środowisku

- `assembleDebug` przeszedł (Kotlin + natywny libopus przez oficjalny CMake opus 1.6.1 + pakietowanie). APK: `TelMic.apk` w głównym folderze projektu (debug, arm64-v8a — na własnej maszynie bat buduje wszystkie architektury z `abiFilters`).
- Po drodze kompilator wykrył i naprawiono: API mDNS w Androidzie 17 (`onStartDiscoveryFailed` + `ServiceInfoCallback`), pakiet skanera QR (ML Kit `GmsBarcodeScanning`), kolejność launcherów uprawnień, typ klucza Keystore (`SecretKey`).
- Wrapper Gradle 9.6.1 wygenerowany (`gradlew`/`gradlew.bat` w projekcie) — baty nie wymagają osobnej instalacji Gradle.
- **Działania na fizycznym telefonie nie sprawdzono** (brak urządzenia w środowisku) — patrz B2. Nowe funkcje ekranu (lista „Ostatnie komputery”, przełącznik wygaszania ekranu, duże wyciszenie) wymagają potwierdzenia w B2/B4.

### A6. Pakiet dystrybucyjny (baty + gotowe artefakty) — ✅ przygotowany

- `ZBUDUJ-WSZYSTKO.bat` / `ZBUDUJ-KOMPUTER.bat` / `ZBUDUJ-TELEFON-APK.bat` / `WGRAC-APK-NA-TELEFON.bat` w głównym folderze; `URUCHOM-KOMPUTER.bat` startuje gotowy EXE bez kompilacji.
- Gotowa aplikacja komputerowa: `release/TelMic-Windows/TelMic.exe` (publikacja self-contained win-x64; uruchomienie UI wymaga Windows — tu tylko kompilacja/publikacja, patrz B1).
- Integracja mock↔FakePhone po zmianach: PASS (60 pakietów, nonce unikalne, STOP→cisza→START).

---

## B. Testy ręczne — wymagają Twojego sprzętu (telefon + Windows)

Wykonaj kolejno; przy każdym zaznacz ✅/❌ i zapisz spostrzeżenia. Kryteria odbioru zlecenia
oznaczono **[K]**.

### B1. Instalacja i kreator (świeży Windows 10 i 11) **[K]**

1. Zainstaluj TelMic z instalatora na czystym Windows 10 22H2 i na Windows 11.
2. Kreator: pozycja VB-CABLE — zainstaluj sterownik z oficjalnej strony VB-Audio (jako administrator), ewentualny restart, „Sprawdź ponownie” → zielono; urządzenia „CABLE Input/Output” widoczne w ustawieniach dźwięku; **domyślne głośniki/mikrofon bez zmian**.
3. Zapora: dodaj reguły (UAC) → ponowne sprawdzenie zielone; w zaawansowanej zaporze reguły istnieją z profilem „Prywatny”.
4. Profil sieci: zmień sieć na „Publiczną” → kreator zgłasza; zmień na „Prywatną” → OK.
5. Zgoda na mikrofon dla aplikacji klasycznych: wyłącz → kreator ostrzega; włącz → OK.
6. ADB: zaakceptuj licencję i pobierz platform-tools; sprawdź, że `adb.exe` działa (`adb version`).
7. Odinstalowanie: reguły zapory usunięte; zapytanie o usunięcie danych TelMic działa; VB-CABLE zostaje (zgodnie z projektem).

### B2. Kabel USB — pierwszy dowód działania **[K]**

1. Włącz opcje programisty (7× numer kompilacji) i **Debugowanie USB**.
2. Podłącz kabel danych; na telefonie: „Zawsze zezwalaj na ten komputer” + Zezwól.
3. TelMic (PC) ma wykryć urządzenie i ustawić reverse (wpis w dzienniku).
4. Na telefonie instalacji przez `adb install -r` (scripts) — bez błędów podpisu.
5. Otwórz aplikację telefonu → **Połącz** → połączony kablem w < 5 s **[K]**, bez prośby o ACCESS_LOCAL_NETWORK.
6. Parowanie: kod zgodny na obu ekranach, „Sparuj” na telefonie → sparowane; sekret zapisany (PC: plik DPAPI).
7. W Discordzie/Teams/OBS wybierz **CABLE Output** i mów — głos słychać, poziom w TelMic rośnie.
8. Zgaś ekran telefonu: głos dalej płynie (30+ s obserwacji). **[K]**
9. Odmów zgody na sieć lokalną (ustawienia aplikacji) → kabel dalej działa. Odmów zgody na mikrofon → aplikacja pokazuje komunikat i nie nagrywa.
10. Wypnij kabel w trybie Auto → dźwięk wraca po Wi-Fi w ~3 s (gdy wcześniej sparowano po Wi-Fi albo sparuj najpierw kablem, potem odłącz) **[K]**.
11. Stany ADB: „unauthorized” (bez zezwolenia) i „offline” (przerwane USB) pokazują ludzkie komunikaty w dzienniku TelMic; po naprawie reverse ustawia się sam.

### B3. Wi-Fi (opcjonalnie po sparowaniu kablem)

1. Rozłącz kabel; telefon+PC w tej samej zwykłej sieci Wi-Fi; **Połącz** → połączenie < 5 s (mDNS znajduje PC) **[K]**.
2. Odmów ACCESS_LOCAL_NETWORK przy pierwszym pytaniu (Android 17) → komunikat z przyciskiem do ustawień; po zezwoleniu działa.
3. Sieć gościnna / izolacja klientów: połączenie nie działa (oczekiwane) — sprawdź komunikat diagnostyczny. PRZESTAW profil sieci na Publiczną: Windows może blokować (diagnoza w aplikacji).
4. VPN włączony na telefonie i/lub PC: zanotuj zachowanie/komunikat.
5. Ręczne IP (Ustawienia telefonu) oraz kod QR (skan z okna TelMica) — oba prowadzą do połączenia.
6. Zablokuj UDP w zaporze routera/PC (reguła wychodząca/przychodząca UDP 52342 deny): po ponownym połączeniu CONFIG powinien przełączyć audio na TCP i dźwięk działać.
7. Restart routera podczas połączenia → samopowrót albo jasny powód (komunikat) **[K]**.

### B4. Dźwięk: jakość, opóźnienie i bufor

1. Zmierz opóźnienie „przez powietrze”: nagraj w OBS ścieżkę z CABLE Output i klaskanie przy telefonie albo użyj wskazanej w aplikacji wartości bufora; orientacyjnie: kabel < 80 ms **[K]**, dobre Wi-Fi < 150 ms **[K]** (pomiary zapisz — zależą od telefonu/Discordzie).
2. Profile Rozmowa vs Czysty: echo/szum/końcówki słów; jakość 32 vs 64 kb/s.
3. Zakryj router ręką / podejdź dalej: słychać PLC/FEC (bez dziur); DTX: cisza nie brzmi jak utrata.
4. Gdy żaden program nie używa mikrofonu: telefon nie nagrywa (brak powiadomienia o nadawaniu / stan „czuwanie”); otwórz Discord (używa CABLE Output) → START w ~1–2 s; zamknij Discord → STOP po ~5 s.
5. „Zawsze nadawaj” wł.: nadawanie od razu po połączeniu.
6. Wyciszenie: przycisk telefonu, przycisk w TelMic, zasobnik i **Ctrl+Alt+M** — cisza po stronie PC, poziom 0.
7. Rozmowa telefoniczna w trakcie nadawania → komunikat „system wyciszył nagrywanie” na obu urządzeniach; po rozmowie dźwięk wraca sam **[K]**.
8. Uśpienie/wybudzenie komputera podczas połączenia → powrót albo zrozumiały powód; reverse ADB po wybudzeniu działa **[K]**.

### B5. Długodystansowe (2 godziny) **[K]**

1. Start nadawania ze zgaszonym ekranem; co 15 min zanotuj: działa?, opóźnienie (okno TelMic), trzaski?
2. Po 2 h: brak zerwań, opóźnienie nie urośnięte, brak narastających trzasków (dryf skompensowany).
3. Bateria (Android): przed i po —
   `adb shell dumpsys batterystats --reset`, po teście
   `adb shell dumpsys batterystats | findstr /i "Estimated consumption"` / raport baterii aplikacji.
   Cel weryfikacyjny: **< ~5%/h nadawania po Wi-Fi ze zgaszonym ekranem** — zapisz prawdziwy wynik także, gdy cel nie wyjdzie **[K]**.
4. Restart nagrywania przy zgaszonym ekranie (STOP→START przez zamknięcie/otwarcie Discordzie) — sprawdź, czy wraca **dźwięk, a nie cisza**. Jeśli cisza: zanotuj model telefonu i wersję Androida; obejście: „Zawsze nadawaj” (większy koszt baterii) — dopisz tu wynik.

### B6. Agresywne oszczędzanie baterii (Xiaomi/Huawei/Oppo/Samsung i pokrewne)

1. Bez wyłączeń: zgaś ekran — czy aplikacja jest zabijana w tle?
2. Ekran „Oszczędzanie baterii”: prośba o wyłączenie optymalizacji + ręczne kroki; po zastosowaniu powtórz B5 (przynajmniej 15 min).

### B7. Bezpieczeństwo — szybkie sprawdzenia

1. Inny (niesparowany) telefon próbujący połączyć się z tym samym PC: brak danych audio, komunikaty po ludzku; PC nie wysyła dźwięku do obcego.
2. Sparowany telefon po „Zapomnij sparowany komputer” + zmiana certyfikatu PC (nowy profil Windows): komunikat o niezgodnym certyfikacie; ponowne parowanie działa.
3. Zmiana kodu parowania o 1 cyfrę: odmowa z komunikatem.
4. Certyfikat PC to ten przypięty podczas parowania (telefon pamięta odcisk).

### B8. Kreator/instalator na świeżym systemie — checklist końcowa **[K]**

- [ ] Czysty Win10 22H2: instalacja wg `README_PL.md` bez pytań do developera.
- [ ] Czysty Win11: jw.
- [ ] `adb install` APK działa; aplikacja startuje tylko po otwarciu (brak startu po restarcie telefonu — zgodnie z Androidem 17).
- [ ] Eksport diagnostyki tworzy ZIP w Dokumentach z raportem i logiem.

---

## C. Znane ograniczenia / ryzyka do potwierdzenia na sprzęcie

- Kompilacja Kotlin w tym środowisku: patrz A5 (wynik końcowy w rozmowie). Kod Android nie był uruchamiany na emulatorze (brak obrazu/emulatora w środowisku agenta) — pierwszy prawdziwy run to B2.
- `WasapiPlayer` (NAudio 3.4) z `DeviceMixFormat` i sterownik VB-CABLE: potwierdzić w B1/B2 (inny format urządzenia niż 48 kHz stereo wymusi resampling — działać ma nadal).
- Wykrywanie sesji mikrofonu (B4.4): niektóre aplikacje otwierają mikrofon stale (wtedy START zostanie; STOP dopiero po ich zamknięciu) — to zachowanie zgodne z projektem, potwierdź na Discordzie/Teams.
- mDNS responder (własny) vs NsdManager na różnych routerach: B3.1 na Twoim routerze; w razie problemów fallback (ostatnie IP / QR / ręczne) istnieje.
- GMS Code Scanner wymaga usług Google Play na telefonie; bez nich działa ręczne IP (komunikat w aplikacji).
