# Changelog VAR Mixer

## 2.68.0 — 2026-12-19

- Ustabilizowano wysokość sekcji wejść wirtualnych podczas przełączania zakładek Lokalne i Zdalne (AON).
- Ujednolicono pomarańczowe obramowanie aktywnej zakładki w motywie Graphite.
- Zweryfikowano wielokrotne przełączanie zakładek, w tym pustą listę odbiorników AON.

## 2.67.0

- Dodano automatyczne skalowanie całego interfejsu zależnie od dostępnego miejsca w oknie.
- Dodano ręczne skale 75%, 85%, 100%, 125% i 150%.
- Zapisywanie, import i eksport wybranego ustawienia skali.
- Sprawdzono układy dla ekranów 1920 × 1080, 1366 × 768 oraz 1280 × 720.

## 2.66.0

- Dopracowano wygląd Graphite według makiety: wektorowe ikony, turkusowe mierniki, pierścienie pokręteł i pomarańczowe suwaki.
- Zmieniono nagłówki kanałów, pola wyboru urządzeń Master i układ rejestratora.
- Dostosowano rozmiary kontrolek i sprawdzono widoczność routingu A1–B3.

## 2.65.0

- Wprowadzono motyw Graphite z bocznym menu i działającą macierzą routingu.
- Rejestrator przeniesiono nad pionową listę ośmiu wyjść Master.
- Dodano wyróżnienie wybranego kanału.

## 2.64.0

- Wprowadzono odświeżony interfejs Midnight, ciemne listy wyboru i nowe suwaki.
- Przywrócono zachowanie toru audio z wersji 2.62; eksperymentalna kompensacja zegara z 2.63 została wyłączona.
- Dodano licznik czasu rejestratora.

## 2.63.0 (eksperymentalna)

- Dodano adaptacyjną kompensację różnicy zegarów urządzeń audio i osobne liczniki korekt w diagnostyce CSV.

## 2.62.0

- Fizyczne wejścia WASAPI korzystają z przechwytywania zdarzeniowego z żądanym buforem 10 ms.
- Dodano zabezpieczenie przed nadmiernym narastaniem kolejki audio.
- Ograniczono fałszywe zgłoszenia braków bufora podczas ciszy.
- Rozszerzono raport CSV o średni okres dostarczania próbek wejściowych.
