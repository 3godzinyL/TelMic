# TelMic — start w 2 minuty

Telefon z Androidem działa jak mikrofon komputera z Windows (Discord, Teams, OBS, gry) — kablem USB albo po Wi-Fi. Bez kont i chmury; dźwięk zostaje w Twojej sieci domowej i jest szyfrowany.

Pełna instrukcja krok po kroku: **`docs/README_PL.md`**. Lista testów (też na prawdziwym telefonie): **`docs/TESTY.md`**.

## Pliki .bat w tym folderze

| Plik | Co robi |
|---|---|
| `URUCHOM-KOMPUTER.bat` | **Uruchamia gotową aplikację na komputerze — bez kompilacji.** (exe jest w `release\TelMic-Windows\`) |
| `ZBUDUJ-WSZYSTKO.bat` | Buduje od nowa: aplikację komputerową (EXE) i telefonową (APK). Wymaga, patrz niżej. |
| `ZBUDUJ-KOMPUTER.bat` | Buduje tylko aplikację komputerową do `release\TelMic-Windows\` (+ instalator, gdy jest Inno Setup). |
| `ZBUDUJ-TELEFON-APK.bat` | Buduje tylko aplikację na telefon; świeży `TelMic.apk` ląduje **w tym folderze**. |
| `WGRAC-APK-NA-TELEFON.bat` | Wgrywa `TelMic.apk` na telefon podłączony kablem USB (przez adb). |

## Najszybsza droga (bez żadnego budowania)

1. Dwa razy kliknij **`URUCHOM-KOMPUTER.bat`** — pojawi się okno TelMica (przy pierwszym uruchomieniu kreator poprowadzi Cię przez VB-CABLE, zaporę i zgodę na mikrofon).
2. Wgraj **`TelMic.apk`** (ten w głównym folderze) na telefon: skopiuj plik kablem/pendrivem i dotknij go na telefonie, **albo** podłącz telefon kablem i uruchom `WGRAC-APK-NA-TELEFON.bat`.
3. W aplikacji na telefonie dotknij **Połącz** (tryb Auto → kabel albo Wi-Fi). Przy pierwszym połączeniu porównaj 6-cyfrowy kod na obu ekranach i stuknij **Sparuj** na telefonie.
4. W programie, w którym rozmawiasz (Discord itd.), wybierz mikrofon **„CABLE Output”** i mów do telefonu.

## Duże udogodnienia (już w aplikacji)

- **Ostatnie urządzenia** — na telefonie: lista „Ostatnie komputery” (jedno dotknięcie = szybkie połączenie). Na komputerze: panel „Ostatnie telefony” z adresem i czasem ostatniego połączenia (klik kopiuje adres IP).
- **Ekran wyłączony OK (oszczędzanie baterii)** — na telefonie ekran może się normalnie wygasić podczas rozmowy, a dźwięk dalej płynie. Wyciszysz powiadomieniem (też na ekranie blokady).
- **APK kodem QR z komputera** — w oknie TelMica masz dwa przyciski: „Pokaż kod QR z gotowego APK” udostępnia plik `TelMic.apk` z folderu projektu od razu, bez kompilacji; „Zbuduj APK od nowa…” kompiluje aplikację z kodu (brakującą Javę 21 i Android SDK TelMic pobiera sam). Kod QR pobierania APK skanuj **aparatem telefonu** (otworzy link do pliku), a kod QR połączenia — skanerem w aplikacji TelMic na telefonie (Ustawienia → Zeskanuj kod QR).
- **Szybkie wyciszenie** — duży przycisk na telefonie, akcja w powiadomieniu oraz **Ctrl+Alt+M** na komputerze.

## Budowanie od zera (opcjonalnie)

Wymagane: **Java 21 (JDK)** + **Android SDK** (platforma 37, build-tools 37, NDK 27.2, CMake 3.22.1) + **Gradle 9.6.1** lub Android Studio oraz **.NET 10 SDK**. Potem wystarczy `ZBUDUJ-WSZYSTKO.bat`. Źródła libopus są już w projekcie (`android-app/app/src/main/cpp/opus/`), więc budowanie działa też bez pobierania.

Uwaga: na komputerze, na którym budujesz pierwszy raz, do działania przez kabel potrzebny jest sterownik **VB-CABLE** (kreator w aplikacji przeprowadzi instalację) oraz — tylko do trybu kabla — **ADB** (kreator pobierze je z oficjalnej strony Google po akceptacji licencji).
