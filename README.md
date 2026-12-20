# VAR Mixer

**[Pobierz VAR-Mixer dla Windows x64 (ZIP)](https://github.com/wujeksamozuo86/VAR-Mixer/releases/latest/download/VAR-Mixer-win-x64.zip)**

Rozpakuj cały folder i uruchom **VAR-Mixer.exe**. Jeśli brakuje środowiska .NET 8 Desktop, program startowy automatycznie pobierze je z serwerów Microsoftu. Wtyczka Stream Deck jest w folderze StreamDeckPlugin. Wirtualne sterowniki audio instaluje się osobno. Opcja „Code → Download ZIP” pobiera źródła.

**VirtualAudioRoute Mixer · by OkiemTestera** — mikser i router dźwięku dla systemu Windows. Aktualna wersja: **2.68.0**.

VAR Mixer pozwala niezależnie regulować i przekierowywać sygnał mikrofonów, aplikacji oraz wirtualnych urządzeń audio do głośników, słuchawek, OBS i innych aplikacji. Interfejs Graphite zapewnia szybki dostęp do wszystkich torów audio.

![Główne okno VAR Mixer 2.68](screeny/glowny.png)

## Funkcje

- Konfigurowalne wejścia sprzętowe i wirtualne oraz osiem magistral A1–A5 i B1–B3.
- Mierniki stereo z sygnalizacją przesterowania, regulacja poziomu, mute, solo, EQ, kompresor, gate i efekty głosowe.
- Obsługa WASAPI Shared/Exclusive oraz dodatkowych urządzeń ASIO i WDM-KS, zależnie od dostępnych sterowników.
- Obsługa zainstalowanych wirtualnych kabli, np. VB-CABLE. Do niezależnych wejść i wyjść OBS potrzebne są odpowiednie urządzenia wirtualne.
- Nagrywanie wybranych źródeł i magistral, konfiguracja urządzenia zapasowego oraz opóźnienie wyjść.
- Audio over Network (AON): maksymalnie cztery niezależne nadajniki i cztery odbiorniki w sieci lokalnej. Współpraca z VAR AON na Androidzie, również jako pilot.
- Diagnostyka silnika audio i długotrwałe pomiary CSV, autostart, tray oraz import i eksport ustawień.
- Automatyczne skalowanie interfejsu oraz ręczne skale 75%, 85%, 100%, 125% i 150%.

## Macierz routingu

Szybkie przypisywanie każdego wejścia do magistral A/B.

![Macierz routingu](screeny/routing.png)

## Audio over Network

Konfiguracja strumieni audio między komputerami i telefonami w sieci lokalnej.

![Ustawienia AON](screeny/aon.png)

## Opcje programu

![Menu opcji](screeny/opcje.png)

## Kompilacja

Wymagany jest Windows x64 i .NET 8 SDK. W katalogu repozytorium:

```powershell
dotnet restore PulseRoute.csproj
dotnet publish PulseRoute.csproj -c Release -r win-x64 --self-contained true
```

Uruchom `VAR-Mixer.exe` z katalogu wynikowego `publish`. Wirtualne sterowniki audio instaluje się oddzielnie.

## Historia zmian

Zobacz [CHANGELOG.md](CHANGELOG.md).

Autor: Krzysztof Musiał (OkiemTestera).
