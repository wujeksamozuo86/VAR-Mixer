# VAR-Mixer

Publikacja uzgodnionych zmian w publicznym repozytorium wujeksamozuo86/VAR-Mixer na gałęzi main jest dozwolona. Nie zmieniaj widoczności repozytorium.

Przed edycją sprawdź status, origin i stan zdalny. Zachowaj zmiany użytkownika. Przed publikacją potwierdź właściciela, repozytorium, gałąź, publiczną widoczność i prawo zapisu. Przejrzyj różnice oraz oczekujące commity. Wyklucz sekrety, dane prywatne, nagrania i wyniki kompilacji.

Sprawdź zmienione pliki. Przy zmianach kodu sprawdź kompilację i testy. Zapisz tylko zakres zadania z opisem po polsku. Po zakończeniu opublikuj sprawdzone zmiany, chyba że użytkownik zlecił wyłącznie pracę lokalną. Przy zgodnej historii użyj zwykłego push. W razie braku sieci w Git lub różnej historii użyj wtyczki GitHub i aktualnej bazy zdalnej. Zachowaj pliki istniejące tylko na GitHubie. Nie używaj force push.

Przy konflikcie, błędzie testów lub braku dostępu zachowaj pracę lokalnie i opisz problem. Po wysyłce sprawdź main oraz SHA opublikowanych plików. Odróżnij publikację wybranych plików od pełnej synchronizacji.

## Wydania dla testerów

Po każdym pushu do main GitHub Actions buduje lekką wersję Windows x64 z programem startowym pobierającym brakujące środowisko .NET 8 Desktop z Microsoftu, rozpakowuje ZIP i uruchamia test EXE. Publikuj cały sprawdzony katalog wynikowy jako VAR-Mixer-win-x64.zip z sumą SHA-256 w GitHub Releases. Dołącz biblioteki natywne i folder StreamDeckPlugin. Nie dodawaj plików binarnych do historii źródeł. Przed zgłoszeniem sukcesu sprawdź wynik Windows x64 dla wysłanego SHA, powiązanie wydania z tym commitem i dostępność ZIP. W razie błędu popraw przyczynę i powtórz kontrolę. Zachowaj działający link do latest w README.
