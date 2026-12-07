# ComicBäqqer

ComicBäqqer ist ein Webprogramm (C# / .NET 10, Blazor Server) zum Verwalten und Taggen von Comic-Archiven. Es ist ein Port des
Python-Programms ComicTagger: Archive (CBZ, CBR, CB7, CBT sowie Ordner) werden auf dem Server gelesen, ihre Metadaten
(ComicInfo.xml) bearbeitet und über Comic Vine automatisch ergänzt. Die Bedienung erfolgt im Browser, die Dateien bleiben auf dem Server.

Funktionen (Auswahl):

- Dateiexplorer über freigegebene Ordner, Kachel- und Listenansicht, Filter, Cover und Seiten
- Metadaten-Editor mit Mitwirkenden, Seitenliste, Validierung; Massenbearbeitung mehrerer Dateien mit Vorschau und Rückgängig
- Online-Suche, automatische Identifikation (Cover-Vergleich) und Auto-Tag über Comic Vine
- Umbenennen mit Vorlagen und Vorschau, Konvertieren (CBR/CB7 nach CBZ), Tags löschen/kopieren, Dateiname parsen, CBL-Transformation
- Projekte (Leselisten, CBL-Import mit Zuordnung), Aufträge im Hintergrund, Protokollseite, Einstellungsseite
- Änderungsprotokoll mit Wiederherstellung (ganze Version oder einzelne Felder, auch für ganze Jobs), Papierkorb mit Größenbegrenzung und Verbrauchsanzeige (Einstellungen, „Speicher & Verlauf“)
- Seitenoperationen im Archiv (entfernen, hinzufügen, ersetzen, verschieben) mit Titelseiten- und Mindestseitenschutz
- Intelligente Bildbereinigung: Kandidaten finden, in der Bildprüfung bewerten (Black-/Whitelist), Trockenlauf, Entfernen in den Papierkorb
- Dubletten-Finder (Hash, Seiteninhalt, Heft, Cover) mit Empfehlung, Tag-Übernahme und Papierkorb statt Löschen
- Ablage: Download-Ordner mit Kategorie (Allgemein, Comic, Manga: Comic und Manga verschieben ohne Rückfrage, Allgemein fragt vorher; verschachtelte Ordner: der tiefere gilt) und je ein Zielordner für Comics und Manga (Einstellungen, „Ablage“), Rollensymbole statt Ordnersymbol (Baum, Liste, Breadcrumb, Ordner-Dialog), Einrichtungshinweis im Explorer („Jetzt einrichten“, „Später“, „Nicht mehr anzeigen“), „In Bibliothek verschieben“ mit Vorschau (Bereitschaftsprüfung, Konflikte, Dubletten, Warnung bei Abweichung zwischen Feld „Manga“ und Ordner), Ablage-Art: Dateien einzeln mit Serienordner (Vorlage, Zusammenführen, ähnliche Ordner als Vorschlag) oder ganzen Ordner mitnehmen (Verschieben oder Kopieren, Ausschlussmuster, Verknüpfungen werden nicht verfolgt), prüfendes Kopieren über Laufwerksgrenzen, Rücknahme über das Änderungsprotokoll (auch für Kopien, sie gehen in den Papierkorb), optional nach dem Auto-Tag (bei Allgemein-Dateien mit Pflichtauswahl der Bibliothek)
- Seriennamen-Zusatz beim Auto-Tag (Vorlage wie `{series} (DE)`, pro Ordner oder Projekt gemerkt; die Suche entfernt den Zusatz wieder)
- Tag-Formate Comic Rack (ComicInfo 2.0), Comic Info XML (ComicInfo 2.1) und ComicBookLover (ZIP-Kommentar), Mehrfachauswahl mit Lese-Überlagerung, Spalte „Tags“, Kopierhinweise
- Lücken-Report je Serie, Qualitäts-Dashboard, intelligente Projekte (Filter), Cover-Vergleich und -Austausch, Umbenennen beim Taggen, Tastaturkürzel (`?` zeigt die Hilfe)

## Voraussetzungen

- .NET 10 SDK (siehe `global.json`)
- Optional: 7-Zip-Konsolenprogramm für RAR/CBR (lesen), 7z/CB7 und TAR/CBT (lesen und schreiben).
  Ohne 7-Zip funktionieren CBZ und Ordner; die übrigen Formate werden als „nicht unterstützt“ angezeigt.
- Optional: Comic-Vine-API-Schlüssel (Einstellungen, Tab „Metadatenquellen“) für Online-Suche und Auto-Tag

## Bauen

```
dotnet build ComicBaeqqer.slnx
```

Das Projekt baut ohne Warnungen (Warnungen gelten als Fehler).

## Konfiguration

Alles liegt im Abschnitt `ComicBaeqqer`. Im Repository liegt nur die Vorlage **`src/ComicBaeqqer.Web/appsettings.example.json`** (ohne
persönliche Werte, mit erklärenden Kommentaren). Die eigentliche **`appsettings.json`** ist deine persönliche Datei und von Git
ausgeschlossen, damit Freigaben, Pfade und Token nie auf GitHub landen.

* **Erster Build:** Fehlt `src/ComicBaeqqer.Web/appsettings.json` (frischer Klon), legt der Build sie automatisch aus der Vorlage an und
  kopiert sie neben die `ComicBaeqqer.Web.exe`. Danach trägst du in der **`appsettings.json`** deine Freigaben (`FileAccess:Roots`), den
  7-Zip-Pfad usw. ein. Eigene Änderungen werden vom Build nie überschrieben, solange die Datei in `src/ComicBaeqqer.Web` steht
  (der Build kopiert sie nur, wenn sie neuer ist als die Kopie neben der `exe`).
* **Bearbeiten:** am besten immer die Datei in `src/ComicBaeqqer.Web` ändern und neu bauen. Eine Änderung nur an der Kopie neben der `exe`
  wird beim nächsten Build überschrieben, sobald die Datei in `src` neuer ist. Beim Betrieb ohne Quellcode (veröffentlichte Version) liegt
  die `appsettings.json` einfach neben der `exe`.
* **Neue Einstellungen nach Updates:** Hat die Vorlage neue Einstellungen bekommen, funktionieren Standardwerte aus dem Programm
  automatisch. Willst du sie ändern, übernimm den Eintrag aus `appsettings.example.json` in deine `appsettings.json`.

Reihenfolge (spätere gewinnen): `appsettings.json` → `appsettings.<Umgebung>.json` → Umgebungsvariablen (`ComicBaeqqer__DataDirectory`,
`ComicBaeqqer__FileAccess__Roots__0__Path` usw.) → Kommandozeile. Geheimnisse wie ein Telemetrie-Token setzt du am besten über
Umgebungsvariablen (`ComicBaeqqer__Telemetry__Server__Authentication__Token`).

**Arbeitsordner:** Enthält der Ordner, aus dem das Programm gestartet wird, keine `appsettings.json`, verwendet es automatisch den Ordner der
Programmdatei. Es läuft also auch aus Verknüpfungen, Terminals in anderen Ordnern oder als Dienst mit der richtigen Konfiguration; der
Datenordner (`DataDirectory`, Standard `data`) liegt dann ebenfalls neben dem Programm. Welche Dateien geladen wurden, steht im Start-Log
und unter *Einstellungen → Konfigurationsdateien*. Sind keine Freigaben konfiguriert, erscheint oben ein Hinweis mit dem Pfad, an dem die
Datei erwartet wird.

```json
{
  "ComicBaeqqer": {
    "FileAccess": {
      "Roots": [
        { "Name": "Comics", "Path": "D:\\Comics", "ReadOnly": false },
        { "Name": "Archiv", "Path": "\\\\nas\\archiv\\comics", "ReadOnly": true }
      ],
      "FollowSymlinksOutsideRoots": false,
      "ShowHiddenFiles": false
    },
    "Tools": {
      "SevenZip": { "Path": "C:\\Program Files\\7-Zip\\7z.exe", "TimeoutSeconds": 120, "MaxParallelProcesses": 4,
                    "ExtractCacheDirectory": "", "ExtractCacheMaxMB": 2048, "MaxExtractSizeMB": 4096 }
    },
    "DataDirectory": "data",
    "Security": { "Authentication": "None" }
  }
}
```

- **FileAccess.Roots** („Freigaben“): Nur Pfade innerhalb dieser Wurzeln können angezeigt, gelesen, geschrieben, umbenannt oder
  exportiert werden. Ohne Einträge gibt es keinen Dateizugriff. `Name` ist der Anzeigename (`Comics:/Ordner/Datei.cbz`, nie der
  absolute Serverpfad), `ReadOnly: true` sperrt jede Änderung unterhalb der Wurzel. Symlinks/Junctions, die aus einer Wurzel
  hinausführen, werden abgelehnt (außer `FollowSymlinksOutsideRoots`).
- **Tools.SevenZip.Path**: Pfad zum 7-Zip-Konsolenprogramm. Windows: `C:\Program Files\7-Zip\7z.exe`;
  Linux: `/usr/bin/7zz` (offizielles 7-Zip) oder `/usr/bin/7z` (p7zip). Leer oder fehlend: 7-Zip-Formate sind deaktiviert.
  Das Programm wird nur mit einer Argumentliste gestartet (keine Shell), Dateinamen stehen hinter `--`.
- **DataDirectory**: Einstellungen (`settings.json`), Datenbanken (Index, Projekte, Cache), Bild-Cache und Protokolle.
- **Security.Authentication**: `None` oder `Windows` (Negotiate). Ohne Anmeldung sollte der Server nur lokal oder in einem
  vertrauenswürdigen Netz erreichbar sein, weil jeder Nutzer alle Freigaben bearbeiten kann.

Alle anderen Einstellungen (Dateinamen-Parser, Umbenennen-Vorlagen, Comic-Vine-Schlüssel, Cache-Größen, Explorer) werden auf der
Einstellungsseite im Programm bearbeitet und im Datenverzeichnis gespeichert.

### Telemetrie (OpenTelemetry)

Logs, Traces und Metriken werden nach dem OpenTelemetry-Standard erzeugt (Abschnitt `ComicBaeqqer:Telemetry`, Plan
`docs/plans/10-opentelemetry.md`). Standard: `Enabled = true`, `Mode = "Local"` (OTLP-JSON-Dateien unter
`<DataDirectory>/telemetry`, 14 Tage / 500 MB, `0` = unbegrenzt). Mit `Mode = "Server"` und `Server:Endpoint` (IP, `IP:Port`,
Hostname oder URL; Standardports 4317 gRPC / 4318 HTTP) wird per OTLP an einen Collector, Alloy, Jaeger, Tempo, Loki, Seq oder
Elastic gesendet (`Server:Preset`). Fehlt der Endpunkt oder ist er bzw. die Anmeldung ungültig, fällt ComicBäqqer auf lokales
Speichern zurück und zeigt einen Warnhinweis. Geheimnisse gehören nicht in die `appsettings.json`, sondern in Umgebungsvariablen
oder .NET User Secrets, z. B.:

```powershell
$env:ComicBaeqqer__Telemetry__Mode = "Server"
$env:ComicBaeqqer__Telemetry__Server__Endpoint = "https://otel.example:4318"
$env:ComicBaeqqer__Telemetry__Server__Authentication__Type = "Bearer"
$env:ComicBaeqqer__Telemetry__Server__Authentication__Token = "<token>"
```

Token und Passwort werden nie protokolliert oder angezeigt. Die Einstellungsseite (Tab „Telemetrie“) zeigt den Zustand und die
genauen Schlüssel an.

Weitere Einstellungen (alle unter `ComicBaeqqer:Telemetry`):

| Schlüssel | Bedeutung |
|---|---|
| `Signals:Logs/Traces/Metrics` | einzelne Signale ein-/ausschalten |
| `MinimumLogLevel`, `TraceSampling` | niedrigste Log-Ebene, Anteil aufgezeichneter Abläufe (1.0 = alle) |
| `Local:Directory`, `Local:MaxSizeMB`, `Local:MaxAgeDays` | lokaler Ordner (leer = `<DataDirectory>/telemetry`), Größen- und Altersgrenze (`0` = unbegrenzt) |
| `Server:Preset` | `Generic`, `Collector`, `Alloy`, `Jaeger`, `Tempo`, `Loki`, `Seq`, `Elastic` (setzt nur Standardwerte) |
| `Server:Protocol` | `Grpc` oder `HttpProtobuf` (leer = laut Preset) |
| `Server:SignalEndpoints:Logs/Traces/Metrics` | eigene Adresse je Signal |
| `Server:Authentication:Type` | `None`, `Bearer`, `ApiKeyHeader` (mit `HeaderName`), `Basic`, `Headers` |
| `Server:Tls:CaCertificateFile`, `ClientCertificateFile`, `ClientKeyFile` | eigene Zertifizierungsstelle, mTLS (Zertifikatsprüfung lässt sich nicht abschalten) |
| `Server:TimeoutSeconds`, `Server:WarnAfterFailureMinutes` | Zeitlimit je Sendung, Warnhinweis „Server nicht erreichbar“ nach dieser Dauer |
| `Server:AlsoWriteLocal:Enabled`, `:MaxAgeDays` | zusätzlich lokal speichern (Standard aus), Aufbewahrung in Tagen |
| `IncludeFileNames` | `false` = Dateinamen nur als Hash |

Datenschutz: Keine Comic-Inhalte, keine API-Schlüssel und keine absoluten Serverpfade. Dateien erscheinen als „Freigabe:relativer
Pfad“; auch in Logmeldungen und Ausnahmetexten werden Schlüssel, Token und absolute Pfade entfernt. Die lokalen Dateien
(`logs-`, `traces-`, `metrics-<Datum>.jsonl`) sind OTLP-JSON, eine Zeile je Sendung, und lassen sich mit dem Collector-Empfänger
`otlpjsonfile` nachliefern. Ein volles Laufwerk oder ein langsamer bzw. nicht erreichbarer Server beeinträchtigt die Anwendung
nicht: es werden nur Telemetriedaten verworfen. Änderungen an `appsettings.json` gelten ab dem nächsten Start.

## Starten

Windows (PowerShell):

```
$env:ComicBaeqqer__FileAccess__Roots__0__Name = "Comics"
$env:ComicBaeqqer__FileAccess__Roots__0__Path = "D:\Comics"
dotnet run --project src/ComicBaeqqer.Web
```

Linux:

```
export ComicBaeqqer__FileAccess__Roots__0__Name=Comics
export ComicBaeqqer__FileAccess__Roots__0__Path=/srv/comics
export ComicBaeqqer__Tools__SevenZip__Path=/usr/bin/7zz
dotnet run --project src/ComicBaeqqer.Web
```

Die Adresse (Standard `http://localhost:5180`) steht in `src/ComicBaeqqer.Web/Properties/launchSettings.json`; mit
`ASPNETCORE_URLS` kann sie überschrieben werden.

## Als Server betreiben (Linux, Windows, Docker)

Für den Dauerbetrieb gibt es fertige Release-Archive (Linux x64, Windows x64) und ein Docker-Image (`ghcr.io/toeck98/comicbaeqqer`).
**[docs/HOSTING.md](docs/HOSTING.md)** beschreibt Schritt für Schritt:

- **Linux:** Verzeichnislayout `/opt/comicbaeqqer/{releases,current,data}`, systemd-Unit mit `Restart=on-failure`
- **Windows:** Windows-Dienst (`New-Service` / `sc.exe`) mit Junction `current`
- **Docker:** `docker-compose.yml` mit den Volumes `/data` und `/comics`, Update und Rollback durch Wechsel des Image-Tags
- **Reverse Proxy** mit TLS und WebSockets (Blazor/SignalR) für Nginx und Caddy, Konfiguration über `appsettings.Production.json` bzw.
  Umgebungsvariablen, Updates und Rollback von Hand sowie eine Liste häufiger Probleme

Unter *Einstellungen → System* zeigt ComicBäqqer die installierte Version, die Betriebsart und die veröffentlichten Versionen mit
Changelog; auf Wunsch (Schalter, standardmäßig aus) sucht es täglich nach einer neuen Version und weist in der Kopfzeile darauf hin.
Das Hintergrundkonzept steht in `docs/plans/16-server-hosting-und-updates.md`.

## Comic-Vine-Testserver für die Entwicklung

Zum Ausprobieren von Auto-Tag, Online-Suche und Co. im Browser ohne echten Comic-Vine-Schlüssel liegt unter
`tools/ComicBaeqqer.FakeComicVine` ein kleiner Testserver mit handgebauten Antworten (Suche, Volume, Issue, Issue-Listen,
Titelbilder). Er wird nie mit der App ausgeliefert; die App leitet nur dann dorthin um, wenn sie in der Umgebung `Development`
läuft **und** die Adresse ausdrücklich gesetzt ist.

1. Beispiel-Archive erzeugen (CBZ mit Titelbild, je ein Fall: eindeutiger Treffer, mehrere Treffer, geringe Sicherheit,
   kein Treffer, TPB, Annual, One-Shot, Dateiname mit „(Digital)“; Beschreibung in `SAMPLES.txt`):

   ```
   dotnet run --project tools/ComicBaeqqer.FakeComicVine -- samples D:\Comics\Testarchive
   ```

   Den Ordner in einer Freigabe der App ablegen (`ComicBaeqqer:FileAccess:Roots`).

2. Testserver starten (Standard `http://127.0.0.1:5190`, andere Adresse mit `--urls http://127.0.0.1:5200`):

   ```
   dotnet run --project tools/ComicBaeqqer.FakeComicVine
   ```

3. App in `Development` starten und auf den Testserver zeigen lassen (PowerShell; Linux entsprechend mit `export`):

   ```
   $env:ASPNETCORE_ENVIRONMENT = "Development"
   $env:ComicBaeqqer__Development__ComicVineTestServer__Url = "http://127.0.0.1:5190/api/"
   dotnet run --project src/ComicBaeqqer.Web
   ```

   Im Log erscheint die Warnung „Comic Vine test server active“. Die App benutzt dann diese Adresse für alle Comic-Vine-Abfragen
   und Bilder, schaltet die lokale Ratenbegrenzung ab und nimmt einen Dummy-Schlüssel, falls keiner hinterlegt ist; die
   gespeicherten Einstellungen bleiben unverändert. Damit Funktionen, die einen Schlüssel voraussetzen (Auto-Tag), freigeschaltet
   sind, in den Einstellungen unter „Metadatenquellen“ einen beliebigen API-Schlüssel eintragen (z. B. `test`). Der Knopf
   „Schlüssel testen“ benutzt die im Dialog eingetragene Adresse, nicht die Umleitung.

Der Testserver nimmt jeden nicht leeren `api_key` an; die Startseite (`/`) listet Volumes und Beispiel-Archive. Ein Rauchtest
(`FakeComicVineSmokeTests` in `tests/ComicBaeqqer.Online.Tests`) startet ihn und lässt den echten Comic-Vine-Talker darüber suchen.

## Tests

```
dotnet test --solution ComicBaeqqer.slnx
```

Die Tests liegen unter `tests/` (Core, Online, Tagging, Web inklusive bUnit-Komponententests). Sie benötigen weder Netzwerk noch
ein installiertes 7-Zip.

## Dokumentation

- `docs/ARCHITECTURE.md` – Aufbau und Verträge
- `docs/IMPLEMENTATION-PLAN.md` – Module und Regeln
- `docs/plans/` – Funktionspläne (7-Zip, Explorer, Projekte, Massenbearbeitung, Auto-Tag, Umbenennen, Erweiterungen)
- `docs/spec/` – Spezifikation des Originals mit den im Port behobenen Fehlern
- `docs/PROGRESS.md` – Fortschritt
