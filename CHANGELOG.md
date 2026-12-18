# Changelog

Alle nennenswerten Änderungen an ComicBäqqer werden in dieser Datei festgehalten.

Das Format folgt [Keep a Changelog](https://keepachangelog.com/de/1.1.0/), die Versionierung folgt
[Semantic Versioning](https://semver.org/lang/de/).

## [Unreleased]

## [0.2.1] - 2026-12-18

### Behoben

- **Docker-Image (`.NET 11`):** `/_framework/blazor.web.js` fehlte im Container (HTTP 404, keine Blazor-Interaktivität), weil `dotnet restore` im `Dockerfile` vor `COPY src/` lief und `dotnet publish --no-restore` die erst mit `.razor`-Dateien erkannten Blazor-Framework-Assets ausließ. `--no-restore` im `Dockerfile` entfernt und Build-Prüfung (`test -f .../blazor.web.js`) ergänzt.

## [0.2.0] - 2026-12-18

### Hinzugefügt

- Aufträge in zwei Spuren (Vordergrund und Hintergrund): Speichern im Editor („Speichern“, „Speichern & nächste“) und im Prüfdialog läuft im Hintergrund weiter und wartet nicht hinter langen Läufen; Vordergrund-Anfragen haben Vorrang bei der Comic-Vine-Ratenbegrenzung (Plan 15)
- Auftragsstatus „Benutzeraktion nötig“, wenn nur noch eine Auswahl offen ist, mit Knopf „Jetzt auswählen“; nach der Auswahl wechselt der Auftrag auf „Erfolgreich“
- Auto-Tag: Schalter „Archive nach Erfolg aus Liste entfernen“; Folge-Schritte (Cover, Umbenennen, Bibliothek, Einsortieren) laufen nach manueller Auswahl unter derselben Auftrags-Id
- Cover austauschen für mehrere Dateien als Auftrag mit einem Rückgängig je Lauf; Cover-Vergleich im Dialog „Ausgabe auswählen“
- Bildbereinigung und Dubletten-Entfernung als Aufträge der Auftragsliste; Bildbereinigung als ganzer Auftrag rückgängig zu machen
- Ordner anlegen, umbenennen (F2) und verschieben (auch zwischen Freigaben mit geprüfter Kopie), mit Rückgängig; Ordnerbaum und Liste folgen sofort
- Format-Zusatz beim Ablegen in die Bibliothek: TPB, One-Shot und Annual werden erkannt, „(Digital)“ optional; Auswahl je Zeile in der Übersicht; Kopien von Begleitdateien werden erkannt und in den Papierkorb gelegt
- Qualitäts-Dashboard mit Wochenverlauf, Reader-Prüfung für Komga/Kavita (7 Regeln, Treffer als Projekt anlegen), frei belegbare Tastaturkürzel (Einstellungs-Tab „Tastatur“)
- „Index aufräumen“ für Einträge fehlender Dateien, Lücken-Report für Projekte, Tastaturkürzel Strg+S, Strg+Enter und Strg+K in der Massenbearbeitung
- OpenTelemetry-Spans und -Metriken für Dubletten-Finder, Bildbereinigung, Bibliotheksablage, Einsortieren, Ordneroperationen und Rückgängig
- Comic-Vine-Testserver für die Entwicklung (`tools/ComicBaeqqer.FakeComicVine`) mit Beispiel-Archiven, aktiv nur in der Umgebung `Development`
- GitHub-Actions-Workflows für CI (Build und Tests unter Linux und Windows) und Releases (Archive, Prüfsummen, `release-manifest.json`, Docker-Image)
- Dockerfile, Dependabot-Konfiguration und Pull-Request-Vorlage
- Plan 16 (U1–U9): vollständige Server-Hosting-Unterstützung sowie In-App-Versionsverwaltung mit Update und Rollback
- Hosting-Anleitung `docs/HOSTING.md`: nativ unter Linux (systemd inkl. `ExecStartPre`-Selbstrückschaltung), unter Windows (Dienst) und in Docker, Reverse Proxy mit WebSockets für Nginx und Caddy, Updates und Rollback von Hand
- Versionsanzeige und Update-Prüfung: Einstellungen → System zeigt installierte Version, Betriebsart, Schema-Versionen und die veröffentlichten GitHub-Versionen mit Changelog; „Jetzt nach Updates suchen“, „Diese Version überspringen“, optionale tägliche Prüfung (Schalter, standardmäßig aus) und der Hinweis „Neue Version vX.Y.Z“ in der Kopfzeile
- Ein-Klick-Update und Rollback in der Oberfläche (Einstellungen → System): Bestätigungsdialog mit Changelog, Schema-Warnungen und Fortschrittsanzeige, Download mit Streaming-SHA-256-Prüfung gegen `release-manifest.json`, Zip-/Tar-Slip-sicheres Entpacken, atomares Umlegen von `current`, Gesundheitsprüfung (`update-state.json`) und Neustart-Auslösung (Exit-Code 75)
- Backup-Verwaltung unter Einstellungen → Speicher & Verlauf (Anzahl, Gesamtgröße, Liste, „Backup jetzt anlegen“ und Löschen) sowie `IAdminAccess` / `ComicBaeqqer:Security:Administrators` für Server-Aktionen bei Windows-Authentifizierung
- Neue Einstellungen `General.UpdateRepository` (Standard `toeck98/Comicbaeqqer`), `General.IncludePrereleases`, `General.BackupsToKeep` (Standard 5) und `General.ReleasesToKeep` (Standard 3)
- ComicBäqqer läuft als Windows-Dienst und liest bei einer Server-Installation `<Installation>/appsettings.Production.json` neben dem Ordner `releases`
- Test, der die Schema-Versionen im Release-Workflow mit denen im Code vergleicht
- Wartungsmodus des Auftragsdienstes für beide Spuren (Grundlage für Update und Rollback): neue Aufträge werden abgelehnt, laufende bis zu einem Limit abgewartet und danach abgebrochen; dezenter Hinweis in der Kopfzeile
- Snapshot-Backups von Einstellungen und Datenbank vor einem Update (`<Daten>/backups`): konsistent über die SQLite-Sicherung, atomar mit Integritätsprüfung, Aufbewahrung der letzten Backups plus je Version das jüngste (neue Einstellung `General.BackupsToKeep`, Standard 5), Wiederherstellung
- Schema-Prüfregeln für Update und Rollback (Zwischenversion, Warnung, direkter Rollback, Rollback mit Backup, Sperre ohne passendes Backup)

### Geändert

- Upgrade von .NET 10 auf .NET 11 (`net11.0`, SDK `11.0.100`, Docker-Images `dotnet/sdk:11.0` & `aspnet:11.0`, aktualisierte Pakete und CI-/Release-Workflows)
- Der Schalter „Beim Start nach einer neuen Version suchen“ steht jetzt unter Einstellungen → System statt unter „Allgemein“
- Das Docker-Image trägt die Versionsnummer des Release-Tags (vorher immer 0.1.0)
- Aus dem Papierkorb zurückgeholte Bilder kommen als Seite an der alten Position ins Archiv zurück (statt in einen Ordner „(Papierkorb)“); die Wiederherstellung einer ganzen Version baut die Seitenliste aus dem aktuellen Archiv neu
- Fremde Archivkommentare werden auch in Stapelläufen nur nach Bestätigung überschrieben und lassen sich aus dem Änderungsprotokoll wiederherstellen
- Die Spalte „Tags“ zeigt CR/CIX und CBL ohne neue Indizierung; Fehlertexte ungültiger Vorlagen sind auf Deutsch
- Einstellungen zu Cover-Optionen des Auto-Tags, Bildbereinigung und Cover-Vergleich werden dauerhaft in `settings.json` gespeichert
- „Speichern“ in Werkzeugleiste und Menü öffnet in der Massenbearbeitung die Vorschau

### Behoben

- Meldungen von Ordneroperationen, Vordergrund-Aufträgen und Dialogen zeigten absolute Serverpfade
- Rückgängig eines Cover- oder Bildbereinigungs-Laufs ließ die Seitenänderungen als nicht zurückgenommen stehen (ein zweites Rückgängig hätte die Cover erneut getauscht)
- Ablage-Dialog: Status-Spalte auf schmalen Bildschirmen unlesbar, Übersicht des Einsortierens scrollte auf dem Telefon seitlich
- 15 Testfehler unter Linux (atomares Verschieben ohne Überschreiben, Längenbudget für Dateinamen in UTF-8-Bytes, Pfadregeln für `:` und `\`, versteckte Dateien)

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
