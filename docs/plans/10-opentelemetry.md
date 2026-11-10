# Plan 10 – OpenTelemetry

## Ziel

ComicBäqqer erzeugt Telemetrie nach dem **OpenTelemetry-Standard** für **Logs**, **Traces** (Abläufe wie „Auto-Tag
einer Datei“ mit allen Teilschritten) und **Metriken** (Zähler und Dauern). Sie wird wahlweise **lokal gespeichert**
oder **an einen Telemetrie-Server gesendet** (OTLP, z. B. an einen OpenTelemetry Collector, Grafana Alloy, Jaeger,
Seq oder Elastic). Konfiguriert wird alles in `appsettings.json`.

## Konfiguration (`appsettings.json`)

```jsonc
"ComicBaeqqer": {
  "Telemetry": {
    "Enabled": true,                  // false = keine OpenTelemetry-Ausgabe (das normale Log bleibt)
    "Mode": "Local",                  // "Local" | "Server"
    "Signals": { "Logs": true, "Traces": true, "Metrics": true },
    "ServiceName": "ComicBaeqqer",    // erscheint im Telemetrie-Server; zusätzlich Version, Rechnername, Umgebung
    "MinimumLogLevel": "Information",

    "Local": {
      "Directory": "",                // leer = Standardort <DataDirectory>/telemetry
      "MaxSizeMB": 500,               // ältere Dateien werden gelöscht, 0 = keine Größengrenze
      "MaxAgeDays": 14                // 0 = unbegrenzt aufbewahren
    },

    "Server": {
      "Preset": "Generic",            // "Generic" | "Collector" | "Alloy" | "Jaeger" | "Tempo" | "Loki" | "Seq" | "Elastic"
      "Endpoint": "",                 // z. B. "192.168.1.20", "192.168.1.20:4317", "https://otel.local:4318"
      "Protocol": "",                 // leer = laut Preset; "Grpc" (Port 4317) | "HttpProtobuf" (Port 4318)
      "SignalEndpoints": {            // optional: eigene Adresse je Signal (z. B. Logs an Loki, Traces an Tempo)
        "Logs": "", "Traces": "", "Metrics": ""
      },
      "Authentication": {
        "Type": "None",               // "None" | "Bearer" | "ApiKeyHeader" | "Basic" | "Headers"
        "Token": "",                  // für Bearer bzw. ApiKeyHeader
        "HeaderName": "",             // für ApiKeyHeader, z. B. "X-Seq-ApiKey"
        "Username": "", "Password": "", // für Basic
        "Headers": ""                 // freie Header "Name=Wert,Name2=Wert2"
      },
      "Tls": {
        "CaCertificateFile": "",      // eigene Zertifizierungsstelle (selbst signierter Server)
        "ClientCertificateFile": "",  // optional für mTLS
        "ClientKeyFile": ""
      },
      "TimeoutSeconds": 10,
      "WarnAfterFailureMinutes": 5,
      "AlsoWriteLocal": {
        "Enabled": false,             // zusätzlich lokal speichern, ein-/ausschaltbar
        "MaxAgeDays": 14              // 0 = unbegrenzt aufbewahren
      }
    },

    "TraceSampling": 1.0,             // Anteil der aufgezeichneten Abläufe (1.0 = alle)
    "IncludeFileNames": true          // Dateinamen in der Telemetrie (Pfade immer relativ: Freigabe + Pfad)
  }
}
```

**Regeln:**
* `Mode = "Local"`: Telemetrie wird in den lokalen Ordner geschrieben. Fehlt `Local:Directory`, gilt der
  Standardort `<DataDirectory>/telemetry`.
* `Mode = "Server"` mit gültigem `Endpoint`: Senden an den Server.
  * Eine reine IP-Adresse oder ein Hostname ergänzt Schema und Standardport passend zum Protokoll: 4317 für gRPC,
    4318 für HTTP.
  * Mit `AlsoWriteLocal:Enabled` wird zusätzlich lokal geschrieben (gleicher Ordner und Format wie im lokalen Modus),
    aufbewahrt bis `AlsoWriteLocal:MaxAgeDays` (0 = unbegrenzt), zusätzlich begrenzt durch `Local:MaxSizeMB`.
* **`Mode = "Server"` ohne oder mit ungültigem `Endpoint`:** ComicBäqqer **fällt auf lokales Speichern zurück**,
  schreibt eine Warnung ins Log und zeigt in der Oberfläche einen **Warnhinweis**. Der Hinweis ist ein Banner oben:
  „Telemetrie: Kein Server konfiguriert (ComicBaeqqer:Telemetry:Server:Endpoint) – es wird lokal unter … gespeichert.“
  Er lässt sich für die Sitzung ausblenden und erscheint nach einem Neustart wieder, solange die Ursache besteht. Die
  Einstellungsseite zeigt ihn dauerhaft.
* **Server konfiguriert, aber nicht erreichbar:** Der Versand wird wie von OpenTelemetry vorgesehen wiederholt. Halten
  die Fehler länger als einstellbar an (Standard 5 Minuten), erscheint ebenfalls ein Warnhinweis „Telemetrie-Server
  nicht erreichbar“. Mit `AlsoWriteLocal:Enabled` geht dabei nichts verloren; ohne diesen Schalter gehen die Daten der
  Ausfallzeit verloren, sobald der Puffer voll ist. Das steht im Hinweistext.
* Fehlerhafte Konfiguration (unbekannter Modus, negative Werte) führt nie zum Absturz. Es gelten dann die
  Standardwerte, und ein Warnhinweis erscheint (wie KI-REQ-13).
* Änderungen an `appsettings.json` werden beim nächsten Start übernommen. Ein Neuladen im laufenden Betrieb ist
  nicht geplant.

## Vorbereitung auf verschiedene Telemetrie-Server

Da der Server noch nicht feststeht, spricht ComicBäqqer **OTLP** (gRPC und HTTP), das alle gängigen Systeme verstehen.
Ein **Preset** setzt nur passende Standardwerte; jeder Wert lässt sich überschreiben. Was ein System nicht annimmt, wird
für dieses System abgeschaltet, und die Einstellungsseite zeigt einen Hinweis („Jaeger nimmt nur Traces an – Logs und
Metriken werden lokal gespeichert bzw. verworfen“).

| Preset | Protokoll / Port (Standard) | Pfade bei HTTP | nimmt an | Typische Anmeldung |
|---|---|---|---|---|
| Generic / Collector | gRPC 4317 oder HTTP 4318 | `/v1/logs`, `/v1/traces`, `/v1/metrics` | alles | keine oder Header |
| Grafana Alloy | wie Collector | wie Collector | alles (leitet an Loki/Tempo/Mimir weiter) | keine oder Basic |
| Jaeger | gRPC 4317 / HTTP 4318 | `/v1/traces` | nur Traces | keine |
| Tempo | gRPC 4317 / HTTP 4318 | `/v1/traces` | nur Traces | keine oder Basic/Bearer |
| Loki (OTLP) | HTTP 3100 | `/otlp/v1/logs` | nur Logs | keine oder Basic |
| Seq | HTTP 5341 (bzw. 80/443) | `/ingest/otlp/v1/logs`, `/ingest/otlp/v1/traces` | Logs, Traces | API-Key-Header `X-Seq-ApiKey` |
| Elastic (APM/OTLP) | gRPC 8200 bzw. HTTP 8200 | `/v1/…` | alles | Bearer (Secret Token) oder `ApiKey` |

Mit `SignalEndpoints` lassen sich die Signale auf verschiedene Systeme verteilen, z. B. Logs an Loki und Traces an Tempo.
Die Preset-Tabelle wird im Code als Daten gepflegt und mit Tests abgesichert. Dass die Angaben zu Ports und Pfaden für
das jeweils eingesetzte Produkt stimmen, wird beim ersten echten Einsatz geprüft; die Werte lassen sich ohnehin
überschreiben.

## Anmeldung am Server

Unterstützt werden **ohne Anmeldung** und **mit Anmeldung** in allen gängigen Formen:
* `None`: keine Anmeldung.
* `Bearer`: Header `Authorization: Bearer <Token>`.
* `ApiKeyHeader`: eigener Headername mit Schlüssel, z. B. `X-Seq-ApiKey: <Token>` oder Elastic `Authorization: ApiKey <Token>`.
* `Basic`: Benutzername/Passwort (Grafana, Loki, Tempo hinter Proxy).
* `Headers`: beliebige Header-Liste für Sonderfälle.
* **TLS:** HTTPS/gRPC mit TLS über `https://` im Endpunkt; eigene Zertifizierungsstelle und Client-Zertifikat (mTLS)
  über `Tls`. Ein Abschalten der Zertifikatsprüfung ist bewusst nicht vorgesehen.
* **Geheimnisse:** Token und Passwort werden nie protokolliert oder in der Oberfläche angezeigt (nur „gesetzt“). Sie
  können statt in `appsettings.json` auch über Umgebungsvariablen oder .NET User Secrets gesetzt werden, z. B.
  `ComicBaeqqer__Telemetry__Server__Authentication__Token`. Die README beschreibt das.
* Ist eine Anmeldung gewählt, aber unvollständig (z. B. `Basic` ohne Passwort), gilt das wie ein fehlender Endpunkt:
  Rückfall auf lokal mit Warnhinweis.

## Inhalt der Telemetrie

**Logs:** alle bisherigen Logmeldungen (Microsoft.Extensions.Logging) mit Kategorie, Ebene und Ausnahme, verknüpft mit dem
laufenden Ablauf (Trace-Id). Das bisherige Serilog-Logging (Konsole, Datei, In-App-Protokollseite) bleibt unverändert;
OpenTelemetry kommt zusätzlich dazu.

**Traces** (Abläufe mit Teilschritten), u. a.:
* HTTP-Anfragen an ComicBäqqer (ASP.NET Core) und ausgehende Anfragen an Comic Vine sowie den Hash-Server (der
  API-Schlüssel wird aus URLs und Headern entfernt).
* Jobs: Auto-Tag, Massenbearbeitung, Umbenennen, Konvertieren, Ablage in die Bibliothek, Bildbereinigung, Dubletten.
  Jeweils ein Ablauf je Job und ein Teilablauf je Datei mit Ergebnisstatus.
* Teilschritte: Archiv öffnen/lesen/schreiben (inkl. Prüfung), 7-Zip-Aufrufe (Befehl ohne Dateiinhalt, Exit-Code,
  Dauer), Identifikation (Suche, Cover-Vergleich), Cache-Zugriffe, Warten auf das Rate-Limit.

**Metriken**, u. a.:
* verarbeitete Dateien je Aktion und Status (Erfolg, Keine Übereinstimmung, Fehler …)
* Dauer der Jobs und Dateien
* Comic-Vine-Anfragen, Antwortzeiten, Rate-Limit-Wartezeit, Cache-Trefferquote
* 7-Zip-Aufrufe und -Dauer
* Länge der Indexierungs-Warteschlange
* Belegung von Änderungsprotokoll und Papierkorb
* dazu Standardmetriken von .NET (Speicher, Garbage Collector, Threads) und ASP.NET Core (Anfragen, Dauer)

**Datenschutz:** keine Inhalte von Comics, keine API-Schlüssel, keine absoluten Serverpfade. Dateien erscheinen als
„Freigabe + relativer Pfad“ und lassen sich mit `IncludeFileNames = false` ganz ausblenden; dann wird nur ein Hash
angegeben.

## Lokales Speichern

* Für .NET gibt es keinen fertigen Datei-Exporter für OpenTelemetry. ComicBäqqer schreibt die Daten deshalb selbst im
  **OTLP-JSON-Format**, eine Zeile je Datensatz, getrennt nach Logs, Traces und Metriken, mit täglich neuen Dateien.
  Dieses Format kann ein OpenTelemetry Collector später einlesen (Empfänger `otlpjsonfile`) und an einen Server
  nachliefern.
* Größenbegrenzung und Aufbewahrungsdauer wie oben; Aufräumen im bestehenden Wartungsdienst. Der Verbrauch erscheint in
  der Speicherübersicht der Einstellungen (Plan 7, „Speicher & Verlauf“).

## Oberfläche

* **Warnhinweis** (Banner) bei Rückfall auf lokal bzw. bei anhaltenden Sendefehlern, siehe oben.
* **Einstellungsseite, Tab „Telemetrie“ (nur Anzeige):** aktueller Modus, Ziel (Ordner oder Server), aktivierte
  Signale, Status der letzten Übertragung, Anzahl Fehler, belegter Speicher. Der Hinweis, dass die Konfiguration in
  `appsettings.json` erfolgt, nennt die genauen Schlüssel. Ein Knopf öffnet den lokalen Ordner nicht (Serverpfad),
  zeigt aber den Pfad zum Kopieren.

## Technische Umsetzung

* NuGet-Pakete:
  * `OpenTelemetry.Extensions.Hosting`
  * `OpenTelemetry.Exporter.OpenTelemetryProtocol`
  * `OpenTelemetry.Instrumentation.AspNetCore`
  * `OpenTelemetry.Instrumentation.Http`
  * `OpenTelemetry.Instrumentation.Runtime`
  
  Jeweils in aktueller stabiler Version, zentral in `Directory.Packages.props`.
* `TelemetryOptions` (gebunden an `ComicBaeqqer:Telemetry`) mit Validierung und Auflösung des Endpunkts. Daraus
  entsteht der `TelemetryStatus`: wirksamer Modus, Rückfallgrund, letzte Fehler. UI und Einstellungsseite lesen ihn.
* Eine `ActivitySource` und ein `Meter` namens „ComicBaeqqer“ (Core, Online, Tagging nutzen sie über eine kleine
  gemeinsame Klasse), damit die Bibliotheksprojekte nicht von ASP.NET abhängen.
* Eigene Exporter `OtlpJsonFileExporter` für Logs, Traces und Metriken (Rotation, Größenlimit, robust gegen volle
  Festplatte), sowie ein `ExportFailureTracker`, der über einen Wrapper um den OTLP-Exporter anhaltende Fehler erkennt.
* Serilog bleibt der Logger. Die Logs gehen zusätzlich über den OpenTelemetry-Logprovider hinaus (`writeToProviders`),
  damit beide parallel funktionieren.
* Tests: Endpunkt-Auflösung (IP, IP:Port, URL, ungültig), Rückfall samt Warnstatus, Datei-Exporter (Format,
  Rotation, Größenlimit), Schwärzung des API-Schlüssels, Abläufe eines Auto-Tag-Jobs mit einem In-Memory-Exporter. Ein
  Integrationstest prüft gegen einen lokalen OTLP-Empfänger im Test.

## Pakete

| Paket | Inhalt | benötigt |
|---|---|---|
| T1 | Konfiguration (Presets, Signal-Endpunkte, Anmeldung, TLS), Validierung und Endpunkt-Auflösung, OTLP-Versand gRPC/HTTP, lokaler OTLP-JSON-Datei-Exporter mit Größen- und Altersgrenze (0 = unbegrenzt), „Zusätzlich lokal“, Rückfall, `TelemetryStatus`, Warn-Banner, Tab „Telemetrie“ | – |
| T2 | Instrumentierung: Abläufe und Metriken in Jobs, Archiv, 7-Zip, Comic Vine, Cache, Index; Schwärzung; Datenschutzschalter; Speicherübersicht | T1 |
| R9 | Review und Test mit lokalem Speichern und einem echten OTLP-Empfänger (z. B. Collector in einem Test-Container, falls verfügbar, sonst Test-Empfänger) | T1, T2 |

## Entscheidungen (17.10.2026)

1. Der Telemetrie-Server steht noch nicht fest: Vorbereitung auf alle gängigen OTLP-Systeme über Presets und
   Signal-Endpunkte (siehe Tabelle).
2. Anmeldung: **ohne und mit** Anmeldung (Bearer, API-Key-Header, Basic, freie Header) samt TLS.
3. **„Zusätzlich lokal speichern“** ist ein Schalter (Standard aus) mit einstellbarem Höchstalter, 0 = unbegrenzt.
   Das Höchstalter gibt es ebenso für den lokalen Modus.

## Anhang: Spans und Metriken der Dienst-Operationen (Plan 15, Paket O1)

Operationen, die keine Aufträge sind, laufen über `OperationScope` (`Core/Diagnostics`, gleiche Quelle und gleicher Zähler-Satz
"ComicBaeqqer", ohne ASP.NET-Abhängigkeit). Jede Operation erzeugt einen Span (Name = Operationsname) und zwei Metriken:

| Metrik | Art | Attribute |
|---|---|---|
| `comicbaeqqer.operations` | Zähler | `operation`, `status` (`ok`, `failed`, `cancelled`) |
| `comicbaeqqer.operation.duration` | Histogramm (s) | `operation`, `status` |

Der Span trägt immer `operation.name` und `operation.status`; `failed` setzt den Span-Status auf Error (Beschreibung = Code, nie eine
Meldung mit Pfaden), eine ausgelöste Ausnahme nur mit Typ (`exception.type`). Abbruch zählt als `cancelled`, nicht als Fehler.
Ein Lauf mit teils fehlgeschlagenen Dateien bleibt `ok` (Zähler `files.failed`); `failed` nur, wenn alle Dateien scheitern, der
Auftrag `Failed` meldet oder die Vorlage fehlerhaft ist.

| Span (Operation) | Dienst | Attribute |
|---|---|---|
| `duplicates find` | Duplikatsuche | `files.requested`, `duplicates.levels`, `files.examined`, `files.failed`, `duplicates.groups` |
| `duplicates remove` | Duplikate entfernen (`BatchKind.RemoveDuplicates`) | `groups.requested`, `job.id`, `files.processed`, `files.failed`, `files.removed` |
| `duplicates mark` | "Kein Duplikat" | wie `duplicates remove` |
| `imagecleanup detect` | Bilderkennung | `files.requested`, `files.scanned`, `files.failed`, `candidates.added`, `candidates.skipped_as_rated` |
| `imagecleanup run` | Bildbereinigung (`BatchKind.ImageCleanup`) | `files.requested`, `cleanup.dry_run`, `job.id`, `files.processed`, `files.failed`, `pages.removed` |
| `library preview` | Bibliothek: Vorschau | `files.requested`, `rows.total`, `rows.runnable` |
| `library format suffix` | Formatzusatz (je Datei, Kind von `library preview`) | `comic.file`, `format.detected`, `format.source`, `format.applied`, `format.digital`, `format.series_changed` |
| `library file` | Bibliothek: Ablage | `files.requested`, `job.id`, `files.removed_folders`, `files.companions`, `files.processed`, `files.succeeded`, `files.failed`, `batch.outcome` |
| `library undo` | Bibliothek: Rückgängig | `job.id`, Dateizähler, `batch.outcome` |
| `library file after autotag` | Ablage nach Auto-Tag | `files.filed`, `files.not_filed`, `job.id` |
| `foldersort preview` | Ordner-Sortierung: Vorschau | `rows.total`, `rows.moving` |
| `foldersort execute` | Sortierung ausführen | `job.id`, `files.requested`, `files.moved`, `files.removed_folders`, Dateizähler, `batch.outcome` |
| `foldersort undo` | Sortierung rückgängig | `job.id`, Dateizähler, `batch.outcome` |
| `foldersort after autotag` | Sortierung nach Auto-Tag | `files.sorted`, `files.already_sorted`, `files.not_sorted`, `job.id` |
| `folder rename` / `folder move` / `folder create` | `IFolderOperationService` | `folder.location` ("Share:/relativ", bei ausgeschalteten Dateinamen als `folder-<Hash>`), `folder.status`, `folder.code` |
| `folder undo` | Ordneroperation rückgängig | `undo.change_entry`, `folder.status`, `folder.code` |
| `undo bulkedit` | Undo-Journal (Massenbearbeitung) | `job.id`, `files.processed`, `files.failed` (zusätzlich bleibt `comicbaeqqer.files.processed` mit `action=undo`) |

Hinweise: Die Auftrags-Spans (`job <aktion>`) und die Spur-Attribute der Aufträge gehören zu `JobService` (J2). Die Preset-Tabelle
(Ports und Pfade je Produkt) ist weiterhin gegen kein echtes Produkt geprüft. Der Sender-Code (`ComicTelemetry`, `JobScope`,
`OperationScope`) liegt in `Core`; in `Web` bleiben Konfiguration, Planer, Exporter, Endpunkt und Oberfläche, die von ASP.NET und den
OpenTelemetry-Paketen abhängen.

