# TelMic — Twój telefon jako mikrofon komputera

Telefon z Androidem działa jak mikrofon komputera z Windows 10/11. Mówisz do telefonu, a komputer słyszy Cię np. w Discordzie, Microsoft Teams, OBS czy grach — przez kabel USB albo po Wi-Fi, bez wpisywania adresów po pierwszym sparowaniu.

> **Prywatność:** bez kont, chmury i telemetrii. Cały dźwięk zostaje w Twojej sieci domowej, między telefonem a komputerem, i jest szyfrowany (TLS + AES-GCM). Niesparowane urządzenie nie może się połączyć.

---

## Czego potrzebujesz

- Komputer z Windows 10 (wersja 22H2) albo Windows 11, 64-bit.
- Telefon z Androidem 10 lub nowszym (aplikacja wymaga Androida 17 tylko dla części funkcji sieciowych — na starszych wersjach działa tryb podstawowy; na Androidzie 17 budowana jest główna wersja).
- Kabel USB **do transmisji danych** (nie każda ładowarka przewodzi dane!) **albo** tę samą sieć Wi-Fi dla telefonu i komputera.
- Sterownik **VB-CABLE** firmy VB-Audio (szczegóły poniżej) — to on tworzy wirtualny mikrofon „CABLE Output”.

---

## Część 1: Instalacja na komputerze (Windows)

### Krok 1: Instalator TelMic

Uruchom `TelMic-Setup-1.0.0.exe` (jeśli budujesz z kodu — patrz „Dla programisty” na dole).

Instalator:
- kopiuje aplikację (zawiera wszystko, .NET nie trzeba instalować osobno),
- dodaje **regułę zapory tylko dla sieci prywatnych** (porty 52341 TCP i 52342 UDP),
- może opcjonalnie uruchomić instalator sterownika VB-CABLE (tylko jeśli plik instalatora VB-CABLE został dołączony podczas budowania — patrz niżej).

### Krok 2: Sterownik VB-CABLE (wirtualny mikrofon)

TelMic celowo **nie pisze własnego sterownika** (wymagałby podpisu Microsoftu). Używamy sprawdzonego **VB-CABLE** firmy VB-Audio. To donationware — jeśli działa Ci dobrze, wesprzyj twórców dobrowolną darowizną na stronie https://vb-audio.com/Cable/ (to nie warunek działania).

1. Uruchom TelMic — przy pierwszym uruchomieniu otworzy się **kreator**.
2. W pozycji „Sterownik wirtualnego mikrofonu (VB-CABLE)”:
   - jeśli jest zielono („Wykryto: CABLE Input”) — sterownik już masz, pomiń;
   - jeśli nie — kliknij **„Otwórz stronę VB-CABLE”**, pobierz pakiet ze strony VB-Audio i uruchom jego instalator (jako administrator), wybierając instalację sterownika.
3. Po instalacji sterownika może być wymagany **restart komputera**. Po restarcie w ustawieniach dźwięku pojawią się urządzenia **„CABLE Input”** (wyjście) i **„CABLE Output”** (mikrofon).
4. Kliknij w kreatorze **„Sprawdź ponownie”** — powinno być zielono.

> Ważne: instalacja VB-CABLE **nie zmienia** Twoich domyślnych głośników ani mikrofonu. Nic nie musisz przełączać w Windows — TelMic sam gra na „CABLE Input”, a Ty wybierasz „CABLE Output” tylko w programie, w którym chcesz rozmawiać (Discord itd.).

### Krok 3: Pozostałe pozycje kreatora

Kreator sprawdza po kolei i przy każdym problemie mówi, jak go naprawić:

1. **Zapora Windows** — jeśli brakuje reguły, kliknij „Dodaj regułę zapory” (Windows poprosi o potwierdzenie administratora). Reguły dotyczą tylko sieci prywatnych.
2. **Profil sieci** — domowa sieć Wi-Fi/Ethernet powinna być oznaczona jako **„Prywatna”**. Jeśli jest „Publiczna”: Ustawienia → Sieć i internet → Twoja sieć → „Typ profilu sieci: Prywatny”.
3. **Zgoda Windows na mikrofon dla aplikacji klasycznych** — Ustawienia → Prywatność i zabezpieczenia → Mikrofon → włącz „Zezwól aplikacjom klasycznym na dostęp do mikrofonu”. Bez tego Discord/Teams mogą nie usłyszeć „CABLE Output”.
4. **ADB** (potrzebny tylko do trybu kabla) — zaznacz zgodę na licencję Android SDK i kliknij pobieranie; narzędzie pobierze się z oficjalnej strony Google do folderu TelMica. Bez ADB działa samo Wi-Fi.

Po kreatorze aplikacja chowa się do **zasobnika systemowego** (ikona przy zegarze). Podwójne kliknięcie ikony otwiera okno. Zamknięcie okna normalnie tylko chowa aplikację do zasobnika — serwer działa dalej (można to wyłączyć w ustawieniach). Możesz też włączyć autostart z Windows.

---

## Część 2: Instalacja na telefonie (Android)

### Wariant A: przez komputer (zalecane)

1. Podłącz telefon kablem USB z transmisją danych.
2. Na telefonie włącz debugowanie USB (szczegóły w części 3 — zrobisz to raz).
3. Z folderu projektu uruchom:

```
scripts\install-apk.bat   (lub ręcznie:)  adb install -r dist\app-debug.apk
```

Na Linuxie/macOS: `./scripts/install-apk.sh`.

### Wariant C: kod QR z komputera (APK budowany na komputerze)

W oknie TelMica na komputerze jest panel **„Aplikacja na telefon (APK z kodu QR)”**. Kliknij **„Zbuduj APK i pokaż kod do pobrania”** — komputer skompiluje aplikację z tego projektu (panel najpierw wykrywa Javę 21 i Android SDK — statusy widać w panelu; brakujące pobiera przycisk „Pobierz brakujące narzędzia”: Microsoft OpenJDK 21 + Android command-line tools z Google + platform 37/NDK/CMake, ok. 2–3 GB tylko pierwszy raz) i pokaże kod QR. Zeskanuj go telefonem: telefon pobierze APK **bezpośrednio z tego komputera** po sieci domowej (za darmo, bez chmury; adres ma losowy token i działa, dopóki nie klikniesz „Zatrzymaj udostępnianie”). Potem dotknij pobranego pliku, aby zainstalować — Android może poprosić o jednorazową zgodę na instalację z przeglądarki/skanera (dotyczy tylko tego pliku). Jeśli pobieranie nie ruszy, pozwól aplikacji TelMic w zaporze Windows na ruch w sieciach prywatnych (port 52343).

Ten sam pomysł działa też w drugą stronę: kod QR w oknie TelMica (panel „Połącz po Wi-Fi”) prowadzi telefon prosto do komputera — patrz część 4.

### Wariant B: ręcznie

Skopiuj plik APK na telefon (kablem lub np. pendrive’em) i dotknij go w menedżerze plików. Telefon zapyta o zgodę na instalację z tego źródła — zezwolenie dotyczy tylko tej instalacji.

### Uprawnienia (po co są)

Przy pierwszym uruchomieniu aplikacja poprosi o:

- **Mikrofon** — bez niego nie ma nagrywania (to sedno aplikacji).
- **Powiadomienia** — żebyś zawsze widział powiadomienie „TelMic nadaje” z przyciskami Wycisz/Stop.
- **Sieć lokalną** (Android 17, grupa „Urządzenia w pobliżu”) — tylko do szukania komputera po Wi-Fi. **Połączenie kablem USB działa bez tej zgody.** Jeśli odmówisz i wybierzesz tryb „Tylko Wi-Fi”, aplikacja pokaże komunikat z przyciskiem do ustawień.

Aplikacja **nie** uruchamia się sama po restarcie telefonu ani z tła — Android 17 tego zabrania dla mikrofonu i celowo tego nie obchodzimy. Za każdym razem: otwórz aplikację i dotknij **„Połącz”** (ekran może być potem zgaszony — dźwięk dalej płynie).

---

## Część 3: Połączenie kablem USB (najpewniejsze, bez Wi-Fi)

1. Na telefonie włącz **opcje programisty**: Ustawienia → Informacje o telefonie → numer kompilacji — dotknij go **7 razy**.
2. W opcjach programisty włącz **„Debugowanie USB”**.
3. Podłącz kabel USB do komputera (TelMic na komputerze musi działać).
4. Na telefonie pojawi się pytanie o debugowanie: zaznacz **„Zawsze zezwalaj na ten komputer”** i dotknij **Zezwól**.
5. Aplikacja na komputerze sama wykryje telefon i ustawi przekierowanie (`adb reverse`). W aplikacji telefonu dotknij **„Połącz”** — połączenie kablowe wykryje się samo (kabel ma pierwszeństwo w trybie Auto) i **nie wymaga zgody na sieć lokalną**.

> Uwaga: kabel musi przewodzić dane. Jeśli telefon tylko się ładuje, wymień kabel. Problemy „unauthorized” = nie zatwierdzono debugowania na telefonie (krok 4). „Offline” = odłącz i podłącz kabel ponownie.

---

## Część 4: Pierwsze parowanie (raz, potem automatycznie)

Parowanie łączy konkretny telefon z konkretnym komputerem kluczem (6-cyfrowy kod chroni przed obcą osobą w sieci):

1. Uruchom TelMic na komputerze (okno startowe) i aplikację na telefonie.
2. Na telefonie: tryb **Auto** (domyślnie) → **„Połącz”**.
3. Telefon połączy się (kablem albo po Wi-Fi) i komputer wygeneruje **6-cyfrowy kod**, który pojawi się **na obu ekranach**.
4. Porównaj kody. Jeśli są równe, na telefonie kliknij **„Sparuj”**.
5. Gotowe — od teraz łączenie po otwarciu aplikacji telefonu jest automatyczne (także po Wi-Fi, bez kabla).

Kod QR: w oknie TelMica na komputerze jest kod QR z adresem i odciskiem certyfikatu. W telefonie: Ustawienia → **„Zeskanuj kod QR”** — adres zapisze się automatycznie (zapasowa droga, gdy wyszukiwanie sieci nie działa). Możesz też wpisać adres IP ręcznie (Ustawienia → „Wpisz adres ręcznie”).

Połączenie po Wi-Fi: telefon i komputer muszą być w **tej samej, zwykłej sieci domowej** (nie „gościnnej” z izolacją — tam urządzenia się nie widzą). W trybie **Auto** wypięcie kabla przełącza na Wi-Fi samo (po kilku sekundach). Tryby wybierasz na ekranie głównym: **Auto / Tylko kabel / Tylko Wi-Fi**.

---

## Część 5: Rozmowa

1. W Discordzie / Teams / OBS / grze wybierz mikrofon **„CABLE Output”**.
2. Mów do telefonu. Poziom dźwięku widać w oknie TelMica i na telefonie.
3. Ekran telefonu możesz zgasić — dźwięk płynie dalej.
4. **Wyciszenie:** na telefonie przycisk Wycisz, albo na komputerze przycisk w TelMic / zasobniku, albo globalny skrót **Ctrl+Alt+M**. Działa też przycisk Wycisz na powiadomieniu telefonu.
5. **Oszczędzanie baterii:** domyślnie telefon nagrywa tylko wtedy, gdy jakiś program na komputerze faktycznie używa mikrofonu „CABLE Output” (komputer wysyła START/STOP; STOP po ~5 s ciszy). W czuwaniu nie nagrywa i nie trzyma blokad. Opcja **„Zawsze nadawaj”** (większe zużycie baterii) nadaje od razu po połączeniu.

Profile mikrofonu (telefon, ekran główny):
- **Rozmowa** — redukcja echa i szumu (dobre do rozmów, ale może „podjadać” końcówki słów).
- **Czysty** — bez przetwarzania (dobre do nagrań/ASMR, ale echo w głośnikach).

Jakość: **32 kb/s** (domyślna, oszczędniejsza) lub **64 kb/s** (wyższa jakość, wymaga lepszego Wi-Fi).

---

## Rozwiązywanie problemów

| Objaw | Co zrobić |
|---|---|
| „Nie wykryto urządzenia CABLE Input” | Zainstaluj VB-CABLE (kreator, krok 2), czasem zrestartuj komputer, kliknij „Sprawdź ponownie”. |
| Discord nie widzi głosu | Wybierz mikrofon **CABLE Output** w programie; sprawdź zgodę Windows dla aplikacji klasycznych (kreator, krok 4); sprawdź, czy poziom w TelMic rośnie. |
| Telefon się nie łączy po Wi-Fi | Ta sama zwykła sieć (nie gościnna)? Zezwolono na sieć lokalną? Profil sieci „Prywatny”? Wyłącz VPN na czas testu. Użyj kodu QR / adresu ręcznego. |
| „unauthorized” przy ADB | Odblokuj telefon, zaznacz „Zawsze zezwalaj na ten komputer” i Zezwól. |
| „offline” przy ADB | Odłącz i podłącz kabel jeszcze raz. |
| Kabel podłączony, ale brak połączenia | Kabel musi przewodzić dane (wymień). Sprawdź debugowanie USB. Komputer: pobrane ADB? (kreator) |
| Słychać echo | Użyj słuchawek albo profilu „Rozmowa”. |
| Po zgaszeniu ekranu po chwili cisza/przerywanie | Wyłącz optymalizację baterii dla TelMic (ekran „Oszczędzanie baterii” w aplikacji telefonu — szczególnie Xiaomi/Huawei/Oppo/Samsung). Opcjonalnie włącz „Utrzymuj Wi-Fi przy zgaszonym ekranie” (koszt baterii). |
| „System wyciszył nagrywanie” | Np. trwa rozmowa telefoniczna — samo wróci po jej zakończeniu. |
| „Komputer przedstawił inny certyfikat” | Zmieniłeś komputer/klucz: w ustawieniach telefonu „Zapomnij sparowany komputer” i sparuj od nowa. |
| Dźwięk trzeszczy po dłuższym czasie | Zmień jakość na 32 kb/s; przy Wi-Fi podejdź bliżej routera; przez kabel trzaski nie powinny występować. |

Diagnostyka: w TelMic na komputerze **„Eksportuj diagnostykę…”** zapisuje pakiet (raport + dziennik) do folderu Dokumenty — przydatny, gdy prosisz kogoś o pomoc.

Zużycie baterii: nagrywanie po Wi-Fi przy zgaszonym ekranie jest celowo lekkie (Opus 32 kb/s, brak pracy w czuwaniu). Dokładny pomiar na konkretnym telefonie wykonaj według `docs/TESTY.md` (`dumpsys batterystats`) — wartości zależą od modelu telefonu i siły sygnału Wi-Fi.

---

### Ostatnie urządzenia, wygaszanie ekranu, szybkie wyciszenie

- **Telefon → „Ostatnie komputery”**: po udanym połączeniu komputer zapisuje się na liście (nazwa, adres, kabel/Wi-Fi, czas). Stuknięcie karty łączy się od razu z tym komputerem — bez czekania na wyszukiwanie sieci. Wpis możesz usunąć (✕) albo wyczyścić całą listę.
- **Komputer → „Ostatnie telefony”**: panel w oknie głównym z nazwą telefonu, adresem IP i czasem ostatniego połączenia. Kliknięcie kopiuje adres IP do schowka (przydatne przy ręcznym wpisywaniu w telefonie).
- **Ekran może się wygasić (telefon, ekran główny / Oszczędzanie baterii)**: domyślnie włączone — podczas rozmowy możesz normalnie zgasić ekran, a dźwięk dalej płynie (aplikacja trzyma tylko lekką blokadę czuwania podczas nadawania). Wyłącz przełącznik, jeśli chcesz stale włączony ekran.
- **Szybkie wyciszenie**: duży przycisk na ekranie głównym telefonu, akcja „Wycisz” w powiadomieniu (widoczna też na ekranie blokady), na komputerze przycisk w oknie/zasobniku i skrót **Ctrl+Alt+M**.

---

## Dla programisty (budowanie z kodu)

Struktura repozytorium:

```
telefon-mikrofon/
  android-app/    aplikacja na telefon (Kotlin, Jetpack Compose, JNI/libopus)
  windows-app/    aplikacja na komputer (C#, .NET 10, WPF, NAudio/WASAPI)
                  + TelMic.FakePhone (sztuczny telefon CLI do testów)
  protocol/       PROTOCOL.md, wektory testowe, referencja Python + mock PC
  docs/           PLAN.md (decyzje), README_PL.md (ten plik), TESTY.md
  scripts/        budowanie i instalacja jednym poleceniem
```

Wymagane: .NET 10 SDK, Android SDK (platforma 37, build-tools 37, NDK 27.2, CMake 3.22.1), Gradle 9.6.1 (lub Android Studio), Python 3 (testy protokołu).

Szybkie budowanie (pliki .bat w folderze głównym projektu):

```
ZBUDUJ-WSZYSTKO.bat        — komputer (EXE) + telefon (APK do głównego folderu)
URUCHOM-KOMPUTER.bat       — uruchamia gotowy EXE bez kompilacji (release\TelMic-Windows\)
ZBUDUJ-TELEFON-APK.bat     — tylko APK (TelMic.apk w głównym folderze)
WGRAC-APK-NA-TELEFON.bat   — wgrywa APK na telefon przez kabel (adb)
```

Budowanie z linii poleceń:

```
# Windows (PowerShell): testy + publikacja self-contained + instalator (gdy jest Inno Setup 6)
.\scripts\build-windows.ps1

# Android (PowerShell lub bash): pobiera libopus, buduje APK do dist\
.\scripts\build-android.ps1            # debug
.\scripts\build-android.ps1 -Release   # podpisany release (gdy jest signing.properties)
./scripts/build-android.sh             # Linux/macOS

# Instalacja APK: .\scripts\install-apk.bat / ./scripts/install-apk.sh
```

Podpisywanie własnej wersji release (Android): utwórz klucz i plik `android-app/app/signing.properties`:

```
keytool -genkeypair -v -keystore release.keystore -alias telmic -keyalg RSA -keysize 2048 -validity 10000
```

`signing.properties`:

```
storeFile=release.keystore
storePassword=...
keyAlias=telmic
keyPassword=...
```

(proszę, **nie** wrzucaj pliku z hasłami do repozytorium).

VB-CABLE w instalatorze: domyślnie instalator **nie dołącza** sterownika. Aby dołączyć pobrany oficjalnie instalator VB-Audio (dozwolone przez pkt 3.4 regulaminu VB-Audio — pakiet AS-IS z informacją o donationware):

```
.\scripts\fetch-vbcable.ps1 -AcceptLicense
.\scripts\build-windows.ps1
```

ADB celowo nie jest dołączany do instalatora — aplikacja pobiera platform-tools z oficjalnej strony Google po akceptacji licencji (kreator).

Testy automatyczne:

```
cd protocol\reference && python -m pytest -q          # protokół, bufor jittera, dryf (symulacje 2 h)
dotnet test windows-app\tests\TelMic.Core.Tests        # to samo w C# + wektory z protocol/test_vectors
```

Sztuczny telefon CLI (test komputera bez telefonu):

```
TelMic.FakePhone --host 127.0.0.1 --minutes 2 --mode tone   # przez kabel: najpierw adb reverse, patrz TESTY.md
```

Lista testów ręcznych (w tym tego, czego nie dało się sprawdzić bez telefonu/Windows) znajduje się w **`docs/TESTY.md`**. Plan i decyzje projektowe: `docs/PLAN.md`. Specyfikacja sieci: `protocol/PROTOCOL.md`.
