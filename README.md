# Jellyfin Payment Tracker

Privates Jellyfin-Plugin (Jellyfin 12.x, .NET 10, targetAbi 12.0.0.0), das Zahlungsstatus pro Nutzer und Monat verwaltet und eine Excel-Liste ersetzt.

## Stand
- Etappe 1-3: Gerüst, Datenmodell (JSON-Datei), REST-API, Admin-Seite "Zahlungsstatus" (Monatsübersicht mit Haken, Nutzer & Beiträge).
- Etappe 4-5 offen: CSV-Import/-Export, Jahresmatrix, Erinnerungsdienst (Web-Banner, App-Popup). Der Endpunkt `GET /PaymentTracker/MyStatus` liefert schon den eigenen Hinweis.

## Installation (manuell)
1. ZIP aus dem Actions-Artefakt oder Release laden.
2. `Jellyfin.Plugin.PaymentTracker.dll` in `<Jellyfin-Datenordner>/plugins/PaymentTracker_1.0.0.0/` kopieren.
3. Jellyfin neu starten. Die Seite erscheint im Dashboard unter "Zahlungsstatus".

Daten liegen in `<Datenordner>/payment-tracker/data.json` (nicht im Repo, bitte mitsichern).

## API
Admin: `GET Users`, `GET Members`, `PUT/DELETE Members/{userId}`, `GET Month/{yyyy-MM}`, `PUT Payments/{userId}/{yyyy-MM}`.
Jeder Nutzer: `GET MyStatus` (nur eigene Daten).
