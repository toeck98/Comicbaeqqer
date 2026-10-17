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
      "MaxSizeMB": 500,               // ältere Dateien werden gelöscht
      "RetentionDays": 14
    },

    "Server": {
      "Endpoint": "",                 // z. B. "192.168.1.20", "192.168.1.20:4317", "http://otel.local:4318"
      "Protocol": "Grpc",             // "Grpc" (Port 4317) | "HttpProtobuf" (Port 4318)
      "Headers": "",                  // z. B. "Authorization=Bearer abc" für Server mit Anmeldung
      "TimeoutSeconds": 10,
      "AlsoWriteLocal": false         // zusätzlich lokal speichern (Ersatz bei Ausfall des Servers)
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
  * Mit `AlsoWriteLocal` wird zusätzlich lokal geschrieben.
* **`Mode = "Server"` ohne oder mit ungültigem `Endpoint`:** ComicBäqqer **fällt auf lokales Speichern zurück**,
  schreibt eine Warnung ins Log und zeigt in der Oberfläche einen **Warnhinweis**. Der Hinweis ist ein Banner oben:
  „Telemetrie: Kein Server konfiguriert (ComicBaeqqer:Telemetry:Server:Endpoint) – es wird lokal unter … gespeichert.“
  Er lässt sich für die Sitzung ausblenden und erscheint nach einem Neustart wieder, solange die Ursache besteht. Die
  Einstellungsseite zeigt ihn dauerhaft.
* **Server konfiguriert, aber nicht erreichbar:** Der Versand wird wie von OpenTelemetry vorgesehen wiederholt. Halten
  die Fehler länger als einstellbar an (Standard 5 Minuten), erscheint ebenfalls ein Warnhinweis „Telemetrie-Server
  nicht erreichbar“. Mit `AlsoWriteLocal` geht dabei nichts verloren; ohne diesen Schalter gehen die Daten der
  Ausfallzeit verloren, sobald der Puffer voll ist. Das steht im Hinweistext.
* Fehlerhafte Konfiguration (unbekannter Modus, negative Werte) führt nie zum Absturz. Es gelten dann die
  Standardwerte, und ein Warnhinweis erscheint (wie KI-REQ-13).
* Änderungen an `appsettings.json` werden beim nächsten Start übernommen. Ein Neuladen im laufenden Betrieb ist
  nicht geplant.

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
| T1 | Konfiguration, Validierung und Endpunkt-Auflösung, OTLP-Versand, lokaler OTLP-JSON-Datei-Exporter, Rückfall, `TelemetryStatus`, Warn-Banner, Tab „Telemetrie“ | – |
| T2 | Instrumentierung: Abläufe und Metriken in Jobs, Archiv, 7-Zip, Comic Vine, Cache, Index; Schwärzung; Datenschutzschalter; Speicherübersicht | T1 |
| R9 | Review und Test mit lokalem Speichern und einem echten OTLP-Empfänger (z. B. Collector in einem Test-Container, falls verfügbar, sonst Test-Empfänger) | T1, T2 |

## Offene Fragen an dich

1. **Welcher Telemetrie-Server** kommt zum Einsatz (OpenTelemetry Collector, Grafana Alloy/Tempo/Loki, Jaeger, Seq,
   Elastic …)? Für die Konfiguration genügt OTLP, aber der Standard-Port und das Protokoll (gRPC oder HTTP) hängen davon ab.
2. **Braucht der Server eine Anmeldung** (Token/Header)? Dann ist `Headers` vorgesehen.
3. **Bei Ausfall des Servers** zusätzlich lokal speichern: soll `AlsoWriteLocal` standardmäßig an sein?
