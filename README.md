# Jellyfin Payment Tracker

Ein Jellyfin-Plugin zur Verwaltung monatlicher Beiträge und Zahlungsstatus je Nutzer. Es ersetzt eine manuell gepflegte Zahlungsliste direkt im Jellyfin-Dashboard.

**Aktueller Stand:** Version 1.2.2.0 · Jellyfin 12.x · .NET 10 · target ABI 12.0.0.0

## Funktionen

- Monatsübersicht mit Zahlungsstatus, Summen, Fortschrittsanzeige und Statusfiltern
- Jahresmatrix zur schnellen Übersicht aller Monate
- Beiträge je Jellyfin-Nutzer mit Betrag, Fälligkeitstag und Startmonat verwalten
- Manuelles Markieren von Zahlungen inklusive Zahldatum und Notiz
- CSV-Import und -Export
  - Listenformat: `Nutzer;Monat;Bezahlt;Zahldatum;Betrag;Notiz`
  - Matrixformat: `Nutzer;YYYY-MM;...`
  - Import wird zunächst geprüft und erst nach Bestätigung übernommen
  - Vorhandene Zahlungen werden aktualisiert, ohne Dubletten anzulegen
  - Fehlt bei einem importierten Nutzer ein Beitrag, wird ein passender Beitrag aus den Importdaten angelegt
- Erinnerung an offene Beiträge per Jellyfin-Sitzungsbenachrichtigung
- Optionaler Hinweis-Kasten im Jellyfin-Web-Client über das Plugin **File Transformation**
- Optionale serverseitige Wiedergabesperre für Nutzer mit überfälligen Beiträgen

## Installation über das Plugin-Repository

1. In Jellyfin als Administrator **Dashboard → Plugins → Repositories** öffnen.
2. Dieses Repository hinzufügen:

   ```text
   https://raw.githubusercontent.com/dominikramachers/jellyfin-plugin-payment-tracker/main/manifest.json
   ```

3. Den Plugin-Katalog neu laden und nach **Payment Tracker** suchen.
4. Das Plugin installieren und Jellyfin neu starten.
5. Anschließend erscheint im Dashboard die Seite **Zahlungsstatus**.

Falls ein neues Release nicht angezeigt wird, den Katalog neu laden. Hilft das nicht, das Repository entfernen, erneut hinzufügen und den Katalog nochmals laden.

> Die Zahlungsdaten liegen im Jellyfin-Plugin-Datenordner in `payment-tracker/data.json`. Diese Datei sollte mit den Jellyfin-Daten gesichert werden.

## Web-Hinweis und Wiedergabesperre

Der Web-Hinweis benötigt zusätzlich das Plugin [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation). Nach dessen Installation und einem Jellyfin-Neustart registriert Payment Tracker das benötigte Skript automatisch.

Unter **Zahlungsstatus → Erinnerungen** wird angezeigt:

- ob File Transformation erkannt wurde,
- welche Version erkannt wurde,
- ob die Registrierung des Web-Hinweises erfolgreich war,
- ob das Skript in der Weboberfläche vorhanden ist.

Der Hinweis wird angezeigt, sobald ein Beitrag nach Fälligkeit und der konfigurierten Karenzzeit weiterhin offen ist. Die Wiedergabesperre verwendet dieselbe Bedingung und ist standardmäßig deaktiviert.

Wichtige Einschränkungen:

- Der Hinweis-Kasten funktioniert nur im Jellyfin-Web-Client.
- Die Wiedergabesperre wird serverseitig umgesetzt und gilt daher auch für unterstützte Apps und Downloads.
- Administratoren sind standardmäßig von der Wiedergabesperre ausgenommen. Zum Testen empfiehlt sich ein separater Nicht-Admin-Testnutzer.

## Erinnerungen

Der Hintergrunddienst prüft regelmäßig offene Beiträge. Standardmäßig gilt:

- Erinnerung ab **5 Tagen nach dem Fälligkeitstag**
- Erinnerung an dieselbe Sitzung höchstens **einmal in 24 Stunden**

Im Reiter **Erinnerungen** lassen sich Aktivierung, Karenzzeit, Wiederholungsintervall, Überschrift, Hinweistext und Sperrtext anpassen. Dort gibt es außerdem eine Vorschau und die Funktion **Jetzt senden** für einen direkten Test.

> Sitzungs-Popups werden nur an aktive und fernsteuerbare Jellyfin-Sitzungen gesendet. Der Web-Hinweis ist davon unabhängig.

## CSV-Import

Beim Listenformat lautet die Kopfzeile:

```text
Nutzer;Monat;Bezahlt;Zahldatum;Betrag;Notiz
```

Beispiel:

```text
Nutzer;Monat;Bezahlt;Zahldatum;Betrag;Notiz
zimmer;2026-10;Ja;05.10.2026;5,00;Überweisung
melisa;2026-10;Ja;;3,00;
```

Namen müssen exakt den Jellyfin-Nutzernamen entsprechen. Beim Import angelegte Beiträge erhalten den Fälligkeitstag **1**; vorhandene Beiträge werden dabei nicht verändert.

## API

Alle API-Endpunkte liegen unter `/PaymentTracker/`.

### Administratoren

- `GET Users`
- `GET Members`
- `PUT / DELETE Members/{userId}`
- `GET Month/{yyyy-MM}`
- `PUT Payments/{userId}/{yyyy-MM}`

### Angemeldete Nutzer

- `GET MyStatus` – liefert ausschließlich den eigenen Zahlungsstatus und ggf. den Hinweistext.

## Entwicklung und Releases

Der Release-Workflow erstellt bei einem Tag im Format `vX.Y.Z` ein ZIP-Asset für Jellyfin. Nach dem erfolgreichen Upload müssen dessen Prüfsummen ermittelt und die MD5-Prüfsumme in `manifest.json` eingetragen werden.

Beispiel für die Prüfung eines Releases:

```bash
rm -f /tmp/pt.zip; curl -fsSL -o /tmp/pt.zip \
  https://github.com/dominikramachers/jellyfin-plugin-payment-tracker/releases/download/vX.Y.Z/Jellyfin.Plugin.PaymentTracker_X.Y.Z.0.zip \
  && ls -l /tmp/pt.zip && md5sum /tmp/pt.zip && sha256sum /tmp/pt.zip
```

Wichtig: Erst ausführen, wenn das ZIP im GitHub-Release sichtbar ist. `curl -f` verhindert, dass eine Fehlerseite versehentlich als Prüfsummen-Grundlage verwendet wird.

## Lizenz

Privates Projekt für den eigenen Jellyfin-Server.