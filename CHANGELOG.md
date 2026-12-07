# Changelog

Alle nennenswerten Änderungen an ComicBäqqer werden in dieser Datei festgehalten.

Das Format folgt [Keep a Changelog](https://keepachangelog.com/de/1.1.0/), die Versionierung folgt
[Semantic Versioning](https://semver.org/lang/de/).

## [Unreleased]

### Hinzugefügt

- GitHub-Actions-Workflows für CI (Build und Tests unter Linux und Windows) und Releases (Archive, Prüfsummen, `release-manifest.json`, Docker-Image)
- Dockerfile, Dependabot-Konfiguration und Pull-Request-Vorlage
- Plan 15: Server-Hosting sowie In-App-Versionsverwaltung mit Update und Rollback

## [0.1.0] - 2026-10-18

### Hinzugefügt

- Blazor-Server-Webprogramm (.NET 10) zum Verwalten und Taggen von Comic-Archiven (CBZ, CBR, CB7, CBT, Ordner) als Port von ComicTagger
- Dateiexplorer über freigegebene Ordner mit Kachel- und Listenansicht, Filtern, Covern und Seiten
- Metadaten-Editor mit Mitwirkenden, Seitenliste und Validierung; Massenbearbeitung mit Vorschau und Rückgängig
- Online-Suche, automatische Identifikation (Cover-Vergleich) und Auto-Tag über Comic Vine, Seriennamen-Zusatz
- Umbenennen mit Vorlagen, Konvertieren nach CBZ, Tags löschen/kopieren, Dateiname parsen, CBL-Transformation
- Projekte (Leselisten, CBL-Import, intelligente Projekte), Hintergrundaufträge, Protokollseite und Einstellungsseite
- Änderungsprotokoll mit Wiederherstellung und Papierkorb mit Größenbegrenzung
- Seitenoperationen im Archiv, intelligente Bildbereinigung, Dubletten-Finder
- Ablage: Download-Ordner mit Kategorie, „In Bibliothek verschieben“, Einsortieren nach Tags, optional nach dem Auto-Tag
- Tag-Formate Comic Rack, Comic Info XML und ComicBookLover; Lücken-Report, Qualitäts-Dashboard, Tastaturkürzel
- OpenTelemetry-Anbindung (optional)
