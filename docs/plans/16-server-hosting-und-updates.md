# Plan 16 – Server-Hosting und In-App-Versionsverwaltung (Update und Rollback)

> **Nummer geändert (07.12.2026):** Dieser Plan entstand am 13.11.2026 auf GitHub als „Plan 15“, parallel zum lokal umgesetzten
> Plan 15 (`15-auftraege-ordner-formatzusatz-restpunkte.md`). Nach dem Zusammenführen beider Stände heißt er Plan 16; die Abschnitte
> 15.1–15.4 sind jetzt 16.1–16.4. Inhaltlich unverändert. Hinweis für die Umsetzung: Seit Plan 15 (J2) hat `IJobService` zwei Spuren
> (Vordergrund und Hintergrund); der Wartungsmodus (U4) muss beide anhalten.

## Ausgangslage (Stand 13.11.2026)

* ComicBäqqer läuft bisher als `dotnet run` bzw. als veröffentlichter Ordner. Es gibt keinen vorgegebenen Weg, die Anwendung dauerhaft
  auf einem Server zu betreiben, und keine Möglichkeit, eine neue Version einzuspielen oder zurückzunehmen.
* Es gibt jetzt GitHub-Actions-Workflows (`.github/workflows/ci.yml`, `release.yml`), die bei einem Tag `vX.Y.Z` folgende
  Release-Assets erzeugen: `ComicBaeqqer-vX.Y.Z-linux-x64.tar.gz`, `ComicBaeqqer-vX.Y.Z-win-x64.zip`, `checksums.txt` und
  `release-manifest.json`, außerdem ein Docker-Image `ghcr.io/<owner>/comicbaeqqer:<version>` und `:latest`.
* **Die Archive enthalten nur `appsettings.example.json`, nie `appsettings.json`.** Das MSBuild-Target `CreatePersonalAppSettings`
  erzeugt `appsettings.json` beim ersten Build; der Release-Workflow löscht sie vor dem Packen. Ein Update überschreibt dadurch nie die
  Konfiguration des Servers.
* Schon vorhanden: die Einstellungen `General.CheckForNewVersion` und `Ui.DontNotifyAboutThisVersion` (ohne Funktion bisher),
  `AppSettings.SchemaVersion`, die Tabelle `schema_versions(component, version)` in `<DataDirectory>/comicbaeqqer.db`
  (`AppDatabase`) und der Hintergrundauftrags-Dienst `IJobService`.
* **Es fehlt:** ein dokumentiertes Hosting-Modell, eine Versionsanzeige samt Update-Prüfung in der Oberfläche, ein Ein-Klick-Update
  mit Prüfsumme, ein Rollback und ein Schutz davor, dass eine neue Version Einstellungen oder Datenbank so verändert, dass die alte
  Version sie nicht mehr lesen kann.

## 16.1 Hosting-Modell

Zwei gleichwertige Betriebsarten; beide trennen strikt **Programm** (austauschbar) von **Daten und Konfiguration** (bleiben).

### Nativ (systemd / Windows-Dienst)

```
/opt/comicbaeqqer/                 (Windows: C:\ComicBaeqqer\)
├── releases/
│   ├── v0.1.0/                    entpacktes Release-Archiv
│   └── v0.2.0/
├── current  ->  releases/v0.2.0   Symlink (Windows: Junction)
├── appsettings.Production.json    zentrale Konfiguration des Servers
└── data/                          DataDirectory: settings.json, comicbaeqqer.db, history, trash, undo, backups, logs
```

* Der Dienst startet immer `current/ComicBaeqqer.Web.dll` (`WorkingDirectory=/opt/comicbaeqqer/current`). **Das Umschalten einer
  Version ist das Umlegen von `current`** (Symlink atomar per `ln -sfn` plus `mv -T`, Junction: neu anlegen unmittelbar nach Entfernen)
  und ein Neustart des Dienstes.
* Konfiguration kommt **nicht** aus dem Release-Ordner: `appsettings.Production.json` liegt neben `releases/` und wird über
  `ASPNETCORE_ENVIRONMENT=Production` und den Dienst (Konfigurationsquelle mit absolutem Pfad bzw. Umgebungsvariablen
  `ComicBaeqqer__…`) eingebunden. Das beiliegende `appsettings.example.json` ist nur die Vorlage.
* `ComicBaeqqer__DataDirectory` zeigt auf den persistenten Ordner `data/` außerhalb von `releases/`.
* systemd-Unit (Beispiel in der Doku): `Type=notify` oder `simple`, `Restart=on-failure`, `User=comicbaeqqer`,
  `Environment=ASPNETCORE_URLS=http://127.0.0.1:8080`; dahinter ein Reverse Proxy (TLS, Authentifizierung wie bisher über die
  vorhandene Negotiate-/Anmeldekonfiguration). Windows: `sc create` bzw. `New-Service` mit `UseWindowsService`.
* Alte Versionen unter `releases/` bleiben liegen (Rollback-Ziel); die Anzahl wird begrenzt (Standard: 3 zusätzlich zur aktuellen,
  einstellbar), ältere werden beim Update gelöscht, **nie** `current` und nie die Zielversion eines laufenden Vorgangs.

### Docker

* Image `ghcr.io/<owner>/comicbaeqqer` mit den Tags `<version>` und `latest` (Dockerfile im Repository, Multi-Stage auf
  `mcr.microsoft.com/dotnet/aspnet:10.0`, enthält `7zip` unter `/usr/bin/7zz` und `libfontconfig1`).
* Volumes: `/data` (`ComicBaeqqer__DataDirectory`) und `/comics` (die Comic-Freigaben, in den Einstellungen als Freigaben unter
  `/comics/...` eingetragen). Der Container hat **kein** `appsettings.json`; Konfiguration über Umgebungsvariablen
  (`ComicBaeqqer__…`) oder eine gemountete Datei (z. B. `/data/settings.json` bzw. `appsettings.Production.json`).
* Port 8080 (`ASPNETCORE_URLS=http://+:8080`), TLS und Anmeldung über den Reverse Proxy.
* **Update = Image-Tag wechseln** (`docker compose pull && docker compose up -d`) oder automatisch mit Watchtower auf `latest`.
  Rollback = alten Tag wieder eintragen. Für feste Reproduzierbarkeit wird in der Doku der Versions-Tag empfohlen, nicht `latest`.
* **Die In-App-Aktionen „Update“ und „Rollback“ (16.2) sind im Container deaktiviert** (Erkennung: `DOTNET_RUNNING_IN_CONTAINER=true`
  bzw. kein beschreibbares `releases/`-Layout). Die Update-**Prüfung** und die Anzeige des Changelogs funktionieren weiterhin und
  nennen den Befehl zum Tag-Wechsel. Der Schutz aus 16.3 (Schema-Prüfung, Backup) gilt auch hier: Beim Start prüft die Anwendung die
  Schema-Versionen, und ein Pre-Update-Backup kann in der Oberfläche manuell angelegt werden.

## 16.2 In-App-Versionsverwaltung

### Dienst

```csharp
public interface IUpdateService
{
    InstalledVersionInfo GetInstalled();                       // Version, Build-Datum, Schema-Versionen, Hosting-Art
    Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(bool forceRefresh, CancellationToken ct);
    Task<UpdateCheckResult> CheckAsync(CancellationToken ct);  // neueste Version > installiert? (beachtet DontNotify…)
    Task<UpdatePlan> PrepareAsync(string version, CancellationToken ct);   // Prüfungen aus 16.3, ohne etwas zu ändern
    Task<UpdateResult> InstallAsync(string version, IProgress<UpdateProgress> progress, CancellationToken ct);
    Task<UpdateResult> RollbackAsync(string version, IProgress<UpdateProgress> progress, CancellationToken ct);
    IReadOnlyList<InstalledRelease> GetInstalledReleases();    // Inhalt von releases/ mit Schema-Versionen aus deren Manifest
}
```

* Schnittstelle und Modelle in `ComicBaeqqer.Tagging` (Update-Ordner), Umsetzung mit `HttpClient` (benannter Client, Timeout, Proxy wie
  bei den Online-Quellen), Registrierung in `Program.cs`. Die Dateioperationen laufen über eine kleine Abstraktion
  (`IReleaseStore`: `releases/` auflisten, entpacken, `current` umlegen), damit alles ohne echtes Dateisystem testbar ist.
* **Quelle:** GitHub Releases API des Repositorys (`GET /repos/<owner>/<repo>/releases`), Repository als Einstellung
  (`General.UpdateRepository`, Standard: dieses Repository). Nur veröffentlichte, keine Entwurfs-Releases; Vorabversionen nur mit
  Schalter. Antwort wird im Speicher gepuffert (Standard 6 Stunden, „Jetzt prüfen“ umgeht den Puffer). Ohne Netz oder bei Rate-Limit:
  freundliche Meldung, nie ein Fehler beim Start.
* **Einstellungen:** `General.CheckForNewVersion` (aus = es wird nie ohne Klick im Netz nachgefragt) und
  `Ui.DontNotifyAboutThisVersion` (genau diese Versionsnummer wird nicht mehr als Hinweis gezeigt; eine noch neuere wieder). Der
  Hintergrunddienst prüft beim Start und danach alle 24 Stunden, sofern eingeschaltet.

### Oberfläche (Einstellungen → System)

* Neuer Abschnitt „Version und Updates“ (Einstellungsseite, Tab „System“):
  * **Installierte Version** (aus `AssemblyInformationalVersion`), Hosting-Art (Nativ/Docker), Schema-Versionen von Einstellungen und
    Datenbank.
  * **Verfügbare Versionen** als Liste (Version, Datum, Vorabversion-Kennzeichen), je Eintrag das **Changelog** (Release-Text,
    Markdown, über das vorhandene Markdig/HtmlSanitizer-Rendering) und ein Hinweis, wenn die Version ein Schema-Upgrade enthält
    (16.3).
  * Knöpfe „Jetzt nach Updates suchen“, „Aktualisieren auf vX.Y.Z“, „Diese Version überspringen“ (setzt
    `Ui.DontNotifyAboutThisVersion`).
  * **Installierte Versionen** (Inhalt von `releases/`) mit „Auf diese Version zurückgehen“ (Rollback) und „Löschen“.
* Hinweis außerhalb der Einstellungen: ein dezenter Eintrag in der Kopfzeile („Neue Version vX.Y.Z“), der auf den Abschnitt verweist;
  er erscheint nur, wenn `CheckForNewVersion` an und die Version nicht übersprungen ist.
* Update und Rollback sind **nur für Administratoren** erlaubt (vorhandene Berechtigungsprüfung der Einstellungsseite) und werden im
  Änderungs-/Anwendungsprotokoll festgehalten.

### Ablauf „Ein-Klick-Update“

1. `PrepareAsync`: Release laden, `release-manifest.json` lesen, Prüfregeln aus 16.3 auswerten; Ergebnis wird im Dialog gezeigt
   (Zusammenfassung, Changelog, Warnungen, „Es wird ein Backup angelegt“).
2. Bestätigung. Hintergrundaufträge pausieren (16.3), Backup anlegen.
3. Passendes Asset (`linux-x64.tar.gz` bzw. `win-x64.zip`, nach `RuntimeInformation`) in einen Temp-Ordner im `releases/`-Verzeichnis
   laden und die **SHA-256-Summe gegen den Eintrag in `release-manifest.json`** prüfen (`checksums.txt` dient nur als zweite
   Quelle für die Anzeige). Bei Abweichung: Abbruch, Temp-Ordner löschen, nichts verändert.
4. Entpacken nach `releases/vX.Y.Z.partial`, bei Erfolg umbenennen in `releases/vX.Y.Z` (atomar), Manifest ablegen. Auf Zip-/Tar-Slip
   achten: Einträge mit `..` oder absolutem Pfad lehnen den ganzen Vorgang ab.
5. `current` umlegen und die Anwendung beenden lassen (Prozessende mit Exit-Code, den systemd/Windows-Dienst per `Restart=` neu
   startet). Die Oberfläche zeigt „Neustart …“ und lädt neu, sobald die neue Version antwortet.
6. **Gesundheitsprüfung:** Die neue Version schreibt beim erfolgreichen Start `data/update-state.json` (`confirmed: true`). Bleibt
   die Bestätigung aus (Start schlägt dreimal fehl), schaltet eine kleine Startprüfung (`ExecStartPre`-Skript bzw. Wrapper im
   Dienst) `current` auf die vorherige Version zurück. So bleibt auch ein kaputtes Update ohne Handarbeit reparierbar.
7. Rollback läuft über denselben Weg mit `InstallAsync`-ähnlichem Ablauf, nur ohne Download (Version liegt unter `releases/`).

## 16.3 Zweistufiger Breaking-Change-Schutz und Snapshot-Backups

Eine neue Version kann zwei Dinge ändern, die die alte Version nicht mehr versteht. Beide haben eine eigene Schema-Nummer:

| Schema | Wo gespeichert | Bedeutung |
| --- | --- | --- |
| `settingsSchemaVersion` | `AppSettings.SchemaVersion` in `settings.json` | Aufbau der Einstellungsdatei |
| `dbSchemaVersion` | `comicbaeqqer.db`, Tabelle `schema_versions` (Komponente der Anwendungsdatenbank) | Aufbau der SQLite-Datenbank |

`release-manifest.json` jedes Releases enthält `settingsSchemaVersion` / `dbSchemaVersion` (Schema, das **diese** Version schreibt) und
`minSettingsSchemaVersion` / `minDbSchemaVersion` (älteste Schema-Version, die **diese** Version noch lesen und migrieren kann).
Der Release-Workflow trägt aktuell fest `1` ein; wer ein Schema ändert, passt beide Werte im Workflow und im Code
(`AppSettings.SchemaVersion`, `AppDatabase`-Migrationen) im selben Commit an. Ein Test stellt sicher, dass die Zahlen im Workflow
mit denen im Code übereinstimmen.

### Pausieren der Hintergrund-Jobs

Vor jedem Update und Rollback: `IJobService` nimmt **keine neuen Aufträge** mehr an (Zustand „Wartung“, Oberfläche zeigt einen
Hinweis), laufende Aufträge werden bis zu einem einstellbaren Limit (Standard 2 Minuten) zu Ende geführt und danach **sauber
abgebrochen** (die Aufträge sind abbrechbar und liefern ein Ergebnis, vgl. R12). Erst wenn nichts mehr läuft, beginnt das Backup.
Wird das Update abgebrochen oder scheitert vor dem Umlegen von `current`, endet der Wartungszustand wieder.

### Pre-Update-Backup (Snapshot)

* Ort: `<DataDirectory>/backups/v<AlteVersion>_<Timestamp>/` (Timestamp `yyyyMMdd-HHmmss`, UTC).
* Inhalt: `settings.json` (Kopie) und `comicbaeqqer.db` als **konsistentes SQLite-Backup** über
  `SqliteConnection.BackupDatabase` (nicht per Dateikopie, wegen WAL), dazu eine kleine `backup.json` (alte Version, Schema-Versionen,
  Zeitpunkt, Anlass).
* **Atomar:** Es wird in `…/<name>.partial` geschrieben und erst nach erfolgreichem Abschluss (inkl. `PRAGMA integrity_check` der
  Sicherung) in den endgültigen Namen umbenannt. Ein unvollständiges Backup wird nie als gültig angesehen und beim nächsten Start
  aufgeräumt. Schlägt das Backup fehl, **findet kein Update statt**.
* Nicht gesichert werden Papierkorb, Verlauf-Originale und Protokolle (zu groß; sie bleiben unverändert, ein Update berührt sie nicht).
* Aufbewahrung: die letzten N Backups (Standard 5) plus das jüngste je Version; Anzeige mit Größe in „Speicher & Verlauf“.
  Auch manuell auslösbar („Backup jetzt anlegen“).

### Prüfregeln

Sei `S`/`D` die Schema-Version von Einstellungen/Datenbank **jetzt** (Datei und Datenbank) und `S_neu`/`D_neu` bzw.
`S_min`/`D_min` die Werte aus dem Manifest der Zielversion.

**Vorwärts-Update:**

1. Ist `S < S_min` oder `D < D_min`, kann die Zielversion die vorhandenen Daten nicht mehr migrieren: Update **blockiert**, Meldung
   „Zuerst auf vX.Y.Z aktualisieren“ (Zwischenversion aus der Releaseliste; ohne Zwischenversion: Hinweis auf manuelle Migration).
2. Ist `S_neu == S` und `D_neu == D`: **normales Update** ohne Warnung, trotzdem mit Backup.
3. Ist `S_neu > S` oder `D_neu > D`: Update erlaubt, aber der Dialog **warnt**, dass nach dem Update ein Zurückgehen nur über das
   Backup möglich ist (Daten werden beim ersten Start der neuen Version migriert). Die Bestätigung nennt das Backup ausdrücklich.
4. Die Migration selbst läuft beim Start der neuen Version (Einstellungen: `SettingsRules`/Migrationsschritte, Datenbank:
   `AppDatabase` mit `schema_versions`). Beim ersten Start schreibt die neue Version die erreichten Schema-Versionen in
   `update-state.json`.

**Rückwärts-Rollback** (Zielversion ist älter als die laufende):

1. Ist die aktuelle Schema-Version **gleich** den Werten, die die Zielversion kennt (`S == S_ziel` und `D == D_ziel`, bzw. liegt im
   Lesebereich `S_min_ziel ≤ S ≤ S_neu_ziel`), wird **direkt umgeschaltet**: nur `current` umlegen, Neustart, kein Datenverlust.
2. Ist `S > S_neu_ziel` oder `D > D_neu_ziel` (**Schema-Downgrade** nötig) und existiert ein **Backup**, das die Zielversion lesen kann
   (`backup.json` der Version ≤ Ziel mit passenden Schema-Werten): Der Dialog zeigt, was verloren geht (alle Änderungen seit
   `<Timestamp>`: Einstellungen, Tags-Verlauf, Projekte, Dubletten-/Bildprüfungsdaten, die in der Datenbank liegen) und bietet
   „Rollback mit Wiederherstellung des Backups“. Vor der Wiederherstellung wird der **aktuelle** Stand ein weiteres Mal gesichert
   (`backups/v<aktuell>_<Timestamp>_vor-rollback`), damit auch dieser Schritt umkehrbar ist. Dann: Jobs pausieren, `settings.json`
   und `comicbaeqqer.db` aus dem Backup zurückschreiben (WAL-/SHM-Dateien der alten Datenbank entfernen), `current` umlegen, Neustart.
3. Ist ein Schema-Downgrade nötig und **kein passendes Backup** vorhanden: Rollback **blockiert** mit klarer Meldung („Die Daten
   wurden von einer neueren Version geändert; es gibt kein Backup, mit dem Version vX.Y.Z sie lesen könnte. Bitte stattdessen die
   neueste Version beibehalten oder ein Backup einspielen“). Es wird nichts verändert.
4. Dateien (Archive in den Freigaben) sind von all dem nicht betroffen; das Backup betrifft nur Einstellungen und Datenbank.

### Fehlerfälle

* Netzwerkfehler, falsche Prüfsumme, zu wenig Plattenplatz (Vorabprüfung: 3× Archivgröße in `releases/`): Abbruch ohne Änderung.
* Kein Schreibrecht auf `releases/` oder `current` ist kein Symlink/keine Junction: Update/Rollback in der Oberfläche deaktiviert mit
  Erklärung; die Anzeige bleibt nutzbar.
* Windows: Junction-Wechsel braucht keine Adminrechte, das Dienstkonto braucht Schreibrecht auf den Installationsordner. Die laufende
  DLL liegt in `releases/<alt>` und ist gesperrt, deshalb wird nie dort hineinentpackt, sondern in ein neues Verzeichnis.

## 16.4 Umsetzungsschritte

| Schritt | Inhalt |
| --- | --- |
| U1 | Hosting-Doku (`docs/HOSTING.md`: systemd-Unit, Windows-Dienst, Docker-Compose, Reverse Proxy), README-Verweis |
| U2 | `IUpdateService`: Version anzeigen, GitHub-Releases abfragen, Puffer, `CheckForNewVersion` / `DontNotifyAboutThisVersion`, Tests mit gefälschtem `HttpMessageHandler` |
| U3 | Oberfläche Einstellungen → System: Version, Releaseliste, Changelog, Kopfzeilenhinweis |
| U4 | Wartungsmodus in `IJobService` (keine neuen Aufträge, Abwarten/Abbrechen) |
| U5 | Backup-Dienst (`BackupDatabase`, atomar, Aufbewahrung, Wiederherstellung) mit Tests auf echter SQLite-Datei |
| U6 | Prüfregeln (Vorwärts/Rückwärts) als reine Funktion mit Tabellentests über alle Schema-Kombinationen |
| U7 | `IReleaseStore`, Download mit SHA-256-Prüfung, sicheres Entpacken, `current` umlegen, Gesundheitsprüfung und Selbstrückschaltung |
| U8 | Ein-Klick-Update und Rollback in der Oberfläche; Docker-Erkennung (Aktionen aus, Hinweis auf Tag-Wechsel) |
| U9 | Schema-Test: Zahlen im Release-Workflow = Zahlen im Code |

**Umsetzungsstand (07.12.2026):** U1, U2, U3 und U9 sind umgesetzt, U4, U5 und U6 sind geschrieben, aber noch nicht gebaut und getestet (Einzelheiten und Abweichungen: `docs/PROGRESS.md`, M12). Festlegungen für die
folgenden Schritte: Der `IUpdateService` enthält nur den Lese-/Prüfteil (`GetInstalled`, `GetReleasesAsync`, `CheckAsync`, zusätzlich
`CheckNowAsync` und das Ereignis `Checked`); `PrepareAsync`, `InstallAsync`, `RollbackAsync` und `GetInstalledReleases` (U4–U8) kommen in ein
eigenes Interface `IUpdateInstaller`, damit die Oberfläche keine Aktionen anbietet, die es noch nicht gibt. `dbSchemaVersion` ist die
Release-Zahl `AppDatabaseSchema.CurrentVersion` (nicht die Komponentenversionen in `schema_versions`); wie U5/U6 die Zahl der *vorhandenen*
Datenbank bestimmen (sie steht noch in keiner Tabelle), ist dort zu entscheiden. Die Serverkonfiguration `appsettings.Production.json`
neben `releases/` wird von der Anwendung selbst geladen (`ConfigurationLayers.ServerConfigFile`).

## Offene Entscheidungen

* Repository und Namensraum des Images stehen erst nach dem ersten Push fest (`<owner>`); bis dahin Platzhalter in der Doku.
* Ob Vorabversionen angeboten werden sollen, ist als Schalter vorgesehen (Standard aus).
* Signierte Releases (Sigstore/`cosign`) sind eine mögliche Ergänzung zur SHA-256-Prüfung, aber nicht Teil dieses Plans, da Prüfsumme
  und Manifest aus derselben Quelle kommen und nur vor beschädigten, nicht vor manipulierten Downloads schützen.
