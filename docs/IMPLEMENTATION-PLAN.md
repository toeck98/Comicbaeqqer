# Implementierungsplan – paralleles Arbeiten in Modulen

Dieses Dokument teilt die Umsetzung von ComicBäqqer in **13 Module** auf, die von ca. 10 Entwicklerinnen und Entwicklern
**gleichzeitig** in getrennten Git-Worktrees bearbeitet werden. Jede Datei unter `src/` und `tests/` gehört genau einem
Modul oder ist **FROZEN** (eingefroren, gehört niemandem). Module sprechen nur über die im Grundgerüst angelegten
Verträge (Interfaces, Modelle, Optionen) miteinander.

Verbindliche Grundlagen, in dieser Rangfolge:

1. `docs/plans/01..05` (Entscheidungen des Auftraggebers: 7-Zip, Explorer, Projekte, Massenbearbeitung, Auto-Tag mit Volume-ID),
2. `docs/ARCHITECTURE.md` (globale Entscheidungen und Querschnittsregeln),
3. `docs/spec/*.md` (Portierungs-Specs mit Testvektoren und Bug-Listen). Erwähnungen von SharpCompress, einer verwalteten
   RAR/7z-Bibliothek, einem externen `rar`-Werkzeug oder einem Tab „RAR Tools“ sind durch Plan 01 überholt.

Stand des Grundgerüsts: Alle Verträge und Modelle sind vollständig und mit XML-Doku versehen, alle Dienste sind in DI
registriert, nur das Verhalten ist ausgelassen (`throw new NotImplementedException("<modul>: see docs/...")`). Die
Solution baut mit 0 Warnungen, alle Smoke-Tests laufen, die Web-App startet und rendert `/`, `/explorer`, `/settings`,
`/jobs` und `/log` (Test `HostStartupTests`).

> **Geändertes Vorgehen (15.10.2026):** Zwei Läufe mit 13 parallelen Agenten in Worktrees sind am Sitzungslimit
> gescheitert, ohne einen Commit zu erzeugen (je ~3 Mio. Tokens in wenigen Minuten, vor allem durch das Einlesen der
> Doku). Die Modulaufteilung unten bleibt als **Zuständigkeitskarte** gültig, umgesetzt wird aber in **kleinen
> Arbeitspaketen nacheinander direkt auf `main`** (ein Agent zur Zeit, Commit nach jedem Paket). Maßgeblich sind
> `docs/PROGRESS.md` (Paketliste, Status) und der Abschnitt „Arbeitsweise“ dort. Die Worktree-/Branch-Regeln in §3
> (Punkte zu Branches/Merge und der Abschnitt „Arbeitsablauf mit Worktrees“) gelten nur, wenn ausdrücklich zwei Pakete
> aus verschiedenen Bereichen parallel laufen.

---

## 1. Modulübersicht

| # | Modul-Key | Inhalt (kurz) | Größe | Hängt ab von (nur Verträge) |
|---|---|---|---|---|
| 1 | `core-metadata` | Metadatenmodell-Verhalten, Merge (KI-REQ-01), IssueString, Text-Utilities, Unicode, Verlage, HTML→Text | L | – |
| 2 | `core-comicinfo` | ComicInfo.xml lesen/schreiben (ComicInfo 2.1, tolerant, reihenfolgetreu) | M | 1 |
| 3 | `core-filesystem` | FileAccessPolicy (Roots), Pfad-Sperren, atomare Dateioperationen, Scanner | M | 1 |
| 4 | `core-archives` | ZIP, Ordner, **7-Zip** (RAR/7z/TAR), Format-Erkennung, ComicArchive-Fassade, Entpack-Cache, Konvertierung, Thumbnails | XL | 1, 2, 3 |
| 5 | `core-filename-parser` | Lexer + beide Dateinamen-Parser, Dateiname → Metadaten | L | 1 |
| 6 | `core-templates-renamer` | TemplateEngine, Renamer, CBL-Transformation, GTIN, ComicVineIdParser, CBL-Leselisten-Parser | L | 1, 3 |
| 7 | `online-comicvine` | Comic-Vine-Quelle, SQLite-Cache, Rate-Limiter, Bild-Cache | XL | 1, 6 |
| 8 | `tagging-identify` | Bild-Hashes, IssueIdentifier (klassisch + Volume-Pfad), Quick-Tag | L | 1, 4, 7 |
| 9 | `tagging-services` | TaggingService, MetadataPreparer, alle Batch-Operationen, Einstellungs-Speicher | XL | 1–8 |
| 10 | `tagging-data` | Metadaten-Index + Indexierungsdienst, Projekte, ReadingListMatcher, gemerkte Volume-Zuordnungen | M | 1, 3, 4, 6, 7 |
| 11 | `bulk-edit` | BulkEditEvaluator (Core), BulkEditService, Rückgängig-Journal, Vorlagen | M–L | 1, 4, 5, 6, 9 |
| 12 | `web-explorer-editor` | Layout/Shell, Explorer, Dateiliste, Editor inkl. Massenbearbeitungsmodus, Cover/Seiten, Seitenliste, Mitwirkende, Endpunkte, Jobs, Protokoll | XL | 3, 4, 9, 10, 11 |
| 13 | `web-dialogs-projects` | Online-Such-/Ausgabe-/Treffer-Dialoge, Auto-Tag-Start/-Prüfung, Umbenennen-Vorschau, Export/Konvertieren, Vorschau Massenbearbeitung, Einstellungen, Vorlagen-Hilfe, Projekte, Leseliste-Import | XL | 6, 7, 8, 9, 10, 11 |

**Besetzungsvorschlag für 10 Personen:** (1) core-metadata · (2) core-comicinfo + core-filesystem · (3) core-archives ·
(4) core-filename-parser, danach Unterstützung core-templates-renamer · (5) core-templates-renamer · (6) online-comicvine ·
(7) tagging-identify · (8) tagging-services · (9) tagging-data + bulk-edit · (10) web-explorer-editor; web-dialogs-projects
übernimmt, wer zuerst fertig ist (bei 11 Personen eigene Person). Abhängigkeiten sind nur Vertragsabhängigkeiten – alle
Module können **sofort** beginnen (fremde Dienste in Tests per NSubstitute ersetzen).

**Integrations-Meilensteine** (Reihenfolge des Zusammenführens, nicht des Arbeitsbeginns):

* **M1 – Datei öffnen und speichern:** core-metadata, core-comicinfo, core-filesystem, core-archives (ZIP + Ordner),
  tagging-services (Lesen/Speichern, Einstellungen), web-explorer-editor (Explorer, Liste, Editor).
* **M2 – Online:** online-comicvine, tagging-identify, tagging-services (Auto-Tag), web-dialogs-projects (Suche, Auto-Tag).
* **M3 – Umbenennen, Konvertieren, 7-Zip:** core-templates-renamer, core-filename-parser, core-archives (7-Zip, Konvertierung).
* **M4 – Projekte und Massenbearbeitung:** tagging-data, bulk-edit, Projekt-UI, Vorschau, Rückgängig.
* **M5 – CBL-Import (letzte Ausbaustufe, Plan 03):** CblReadingListParser, ReadingListMatcher, Import-Dialog.

---

## 2. Eingefrorene Dateien (FROZEN, gehören niemandem)

> **Aufgehoben seit Plan 15 (Paket V1):** Alle hier genannten Dateien dürfen wieder normal geändert werden (die Notizen unter
> `docs/contract-changes/` sind abgearbeitet). Die Tabelle bleibt als Verlauf stehen. Für neue Arbeit gelten nur noch die
> Querschnittsregeln 5, 9, 10, 11 und 13 in Abschnitt 3.

Änderungen nur über `docs/contract-changes/<modul>.md` (siehe dort), umgesetzt vom Lead auf `main`.

| Bereich | Dateien |
|---|---|
| Build | `ComicBaeqqer.slnx`, `Directory.Build.props`, `Directory.Packages.props`, `global.json`, `.gitignore`, `.gitattributes`, **alle** `*.csproj` unter `src/` und `tests/` |
| Doku | `docs/ARCHITECTURE.md`, `docs/IMPLEMENTATION-PLAN.md`, `docs/plans/**`, `docs/spec/**` (inkl. `docs/spec/testdata/`), `docs/contract-changes/README.md` |
| Core | `src/ComicBaeqqer.Core/Configuration/**` (AppPaths, ComicBaeqqerOptions), `src/ComicBaeqqer.Core/DependencyInjection/**`, `src/ComicBaeqqer.Core/Results/**` (OperationStatus, FileResult, ComicBaeqqerException), `src/ComicBaeqqer.Core/Metadata/MetadataField.cs`, `src/ComicBaeqqer.Core/Metadata/MetadataFieldInfo.cs`, `src/ComicBaeqqer.Core/FileSystem/FileLocation.cs` |
| Online | `src/ComicBaeqqer.Online/DependencyInjection/**` |
| Tagging | `src/ComicBaeqqer.Tagging/DependencyInjection/**` (inkl. `FileEventSubscriberActivator`), `src/ComicBaeqqer.Tagging/Data/**` (`AppDatabase`, **`AppDatabaseSchema`** = Schema von `comicbaeqqer.db`) |
| Web | `src/ComicBaeqqer.Web/Program.cs`, `appsettings.json`, `appsettings.Development.json`, `Properties/launchSettings.json`, `DependencyInjection/**`, `Components/App.razor`, `Components/Routes.razor`, `Components/_Imports.razor`, `Dialogs/DialogContracts.cs`, `Services/IDialogLauncher.cs`, `Services/Hosting/**` (MaintenanceService), `Endpoints/EndpointRouteBuilderExtensions.cs` |
| Tests | in jedem Testprojekt `SmokeTests.cs`, `TestData.cs` und die vorhandenen Dateien direkt in `TestData/` (Kopien aus `docs/spec/testdata`); `tests/ComicBaeqqer.Web.Tests/HostStartupTests.cs` |

---

## 3. Regeln für Implementierer

> Seit Plan 15 (V1) sind die Regeln 1–4 (Dateibesitz, stabile Verträge, Änderungswünsche, NuGet-Pakete) und alle „eingefroren“-Hinweise
> aufgehoben. Weiter gelten die Querschnittsregeln 5, 9, 10, 11 und 13 (sowie 6–8 und 12 als Arbeitsweise).

1. **[Aufgehoben seit Plan 15]** **Nur eigene Dateien ändern.** Neue Dateien nur in eigenen Ordnern (Namespace = Ordner-Namespace). Ein eigener
   `_Imports.razor` in einem eigenen Komponentenordner ist erlaubt. Styles und Skripte der Web-Module nur als
   CSS-Isolation (`Komponente.razor.css`) bzw. kollokiertes JS-Modul (`Komponente.razor.js`, per `IJSRuntime` importiert)
   im eigenen Ordner; `wwwroot/**` gehört web-explorer-editor (Downloads wie der Projekt-CSV-Export laufen über ein eigenes
   kollokiertes JS-Modul mit `DotNetStreamReference`).
2. **[Aufgehoben seit Plan 15]** **Verträge sind stabil.** Alle im Grundgerüst öffentlich deklarierten Typen und Member (Interfaces, Records, Enums,
   Optionen, öffentliche Methoden-Signaturen) bleiben unverändert – auch in eigenen Dateien, denn andere Module rufen sie
   auf. Erlaubt: Methodenrümpfe füllen, `private`/`internal` Member und Typen ergänzen, **Konstruktoren eigener
   Implementierungsklassen** um Parameter erweitern, sofern der Parametertyp in DI registriert ist (DI löst sie automatisch auf;
   andere Module instanziieren fremde Implementierungen nicht, sondern nutzen Interfaces/NSubstitute). Neue öffentliche
   Member an eigenen Klassen sind erlaubt, andere Module dürfen sich aber nicht darauf verlassen.
3. **[Aufgehoben seit Plan 15]** **Vertrag reicht nicht?** Zuerst eine interne Hilfsklasse im eigenen Ordner. Wenn das nicht genügt: Änderungswunsch in
   `docs/contract-changes/<modul>.md` eintragen (exakte Signatur, Grund, betroffene Module). **Nie** eingefrorene oder fremde
   Dateien „kurz mal“ ändern.
4. **[Aufgehoben seit Plan 15]** **Keine neuen NuGet-Pakete** (zentral in `Directory.Packages.props`, eingefroren). Bedarf über contract-changes melden.
   SharpCompress und ImageSharp sind ausdrücklich ausgeschlossen.
5. **Immer die ganze Solution bauen und testen**, bevor committet/gemergt wird:
   `dotnet build ComicBaeqqer.slnx` (0 Warnungen, `TreatWarningsAsErrors` in `src/`) und
   `dotnet test --solution ComicBaeqqer.slnx` (alle Tests grün, inkl. `HostStartupTests`).
6. **Tests nur im eigenen Testordner** (siehe Modulbeschreibung). Neue Testdaten nur in
   `tests/<Projekt>/TestData/<modul-key>/` (werden automatisch ins Ausgabeverzeichnis kopiert; Zugriff mit
   `TestData.PathOf("<modul-key>/datei")`). Die gemeinsamen Vektordateien sind Kopien aus `docs/spec/testdata` und werden nie
   verändert. Wo eine Spec „expected_port“/„expectedFixed“/„recommended“ angibt, gilt dieser Wert.
7. **Tests gegen fremde, noch nicht implementierte Module:** Interfaces per NSubstitute ersetzen. Statische Helfer anderer
   Module (z. B. `IssueString`, `TemplateEngine`, `UnicodeText`) dürfen in Tests erst benutzt werden, wenn sie auf `main`
   implementiert sind; bis dahin `[Fact(Skip = "wartet auf core-metadata: IssueString")]`.
8. **Häufig committen**, jeder Commit mit grünem Build. Commit-Nachricht mit Präfix `[<modul-key>] ...`. Regelmäßig `main`
   übernehmen (`git fetch && git rebase main` bzw. `git merge main`) und den eigenen Stand zügig nach `main` mergen.
9. **Sprache:** UI-Texte Deutsch; Code, Kommentare, XML-Doku, Log-Meldungen, Exception-Texte und `FileResult.Message` Englisch
   (die UI übersetzt Status/Meldungen bei Bedarf).
10. **Querschnittsregeln aus `docs/ARCHITECTURE.md` gelten überall:** jeder Dateizugriff über `IFileAccessPolicy`; atomare,
    verifizierte Schreibvorgänge; Pfad-Sperre beim Schreiben; Fehler pro Datei isolieren und mit `OperationStatus` +
    Meldung (nennt die Datei) zurückgeben; Metadaten als Kopie weitergeben (nie fremde Instanzen verändern); jede
    asynchrone API mit `CancellationToken`; UI-Updates nur über `InvokeAsync`; Zahlen/Datum kulturinvariant.
11. **Singletons:** Konstruktoren werfen nicht und machen keine I/O (der Host-Starttest instanziiert sie). Abonnieren von
    `IFileEventBus` im Konstruktor ist erlaubt und erwünscht (Index, Projekte, Entpack-Cache, Thumbnails werden beim Start
    durch `FileEventSubscriberActivator` erzeugt).
12. **Stubs:** Ein Modul ist fertig, wenn in seinen Dateien kein `NotImplementedException` mehr steht (Ausnahme: der
    CBL-Import, der als letzte Ausbaustufe geplant ist, darf bis M5 Stub bleiben). Aufrufer fremder Stubs fangen
    `NotImplementedException` nicht dauerhaft ab (nur die Web-Toolbar zeigt bis dahin „Noch nicht implementiert“).
13. **Datenbank `comicbaeqqer.db`:** Das Schema Version 1 steht eingefroren in `AppDatabaseSchema`. Spätere
    Schemaänderungen hängt das besitzende Modul als Version 2, 3, … an die `Migrations`-Liste **in der eigenen Datei** an.
    Pfade werden als Freigabename + relativer Pfad mit `/` gespeichert, Vergleichsschlüssel `path_key` (Windows:
    `UnicodeText.CaseFold`, sonst unverändert).

### Arbeitsablauf mit Worktrees

```powershell
git worktree add ..\cb-core-archives -b module/core-archives main
cd ..\cb-core-archives
# arbeiten, bauen, testen, committen ...
git fetch; git rebase main            # regelmäßig
# Merge nach main (fast-forward oder PR), nur mit grünem Build und grünen Tests
```

Lokal starten: `dotnet run --project src/ComicBaeqqer.Web --launch-profile http` → <http://localhost:5180>. Freigaben und
7-Zip ohne Änderung der eingefrorenen `appsettings*.json` über Umgebungsvariablen setzen, z. B.
`ComicBaeqqer__FileAccess__Roots__0__Name=Comics`, `ComicBaeqqer__FileAccess__Roots__0__Path=D:\Comics`,
`ComicBaeqqer__Tools__SevenZip__Path=C:\Program Files\7-Zip\7z.exe`.

---

## 4. Module im Detail

Abkürzungen für Bug-IDs: Spec 01 `B-xx` = „Known bugs“ in `01-metadata-and-tags.md`, Spec 03 `B-xx` = in `03-archives.md`;
`U-xx` (Spec 02), `FN-xx` (Spec 04), `Txx` (Spec 05), `ID-Bxx`/`QT-xx` (Spec 06), `R-/C-/G-/CLI-xx` (Spec 07), `GM-xx`
(Spec 08), `GD-xx` (Spec 09), `SRC-xx`/`KI-REQ-xx` (Spec 10). Wo ein Bug zwei Module betrifft, ist die Logik beim zuerst
genannten Modul, die UI beim zweiten.

### 4.1 `core-metadata`

* **Dateien:** `src/ComicBaeqqer.Core/Metadata/**` (außer den eingefrorenen `MetadataField.cs`, `MetadataFieldInfo.cs`),
  `src/ComicBaeqqer.Core/Text/**` inkl. `Text/Resources/` (`publishers.json`; neu: `iso_639-3.json`, `iso_3166-1.json` + Lizenztext
  der Debian iso-codes, werden automatisch eingebettet).
* **Tests:** `tests/ComicBaeqqer.Core.Tests/Metadata/`, `tests/ComicBaeqqer.Core.Tests/Text/`.
* **Implementieren:** `GenericMetadata` (Overlay, ApplyDefaultPageList, GetArchivePageIndex, GetCoverPageIndexList, AddCredit,
  GetPrimaryCredit, FixPublisher, ValueEquals, ToDisplayString), `MetadataMerger` (Overlay, MergeLists, ApplyPatch, **Compose** =
  KI-REQ-01-Pipeline), `IssueString`, `IssueNumberComparer`, `WebLink.TryParse`, `TextUtil`, `StrictNumbers`, `UnicodeText`
  (CaseFold aus CaseFolding.txt, NormFold, NormalizeForSearch, RemoveInvalidXmlChars, PyTitle), `TitleText`, `SequenceMatcher`,
  `NaturalPathComparer`, `IsoCodes`, `PublisherRegistry` (inkl. Override-Datei, `Changed`-Event), `HtmlDescriptionCleaner` (AngleSharp).
* **Spec:** 01 §2–§4 (Modell, Verhalten, Merge); 02 §1 (außer §1.6 → core-filename-parser, §1.11/§1.13/§1.23 → core-filesystem,
  §1.12 → core-archives), §2 (Verlage), §3 (IssueString), §4 (URLs); 05 §4.3.1 (HTML→Text), §7.14 (PyTitle); 06 §5.1 (fixed
  combine_notes); 09 §2.3 (natürliche Nummernsortierung, #475); 10 #318.
* **Bugs/Anforderungen:** Spec 01 B-05, B-06, B-08, B-09, B-11, B-12, B-14, B-17; U-01 … U-23 außer U-15 (→ Parser),
  U-17 (→ core-archives), U-18 (→ core-filesystem); T24, T30–T34; SRC-16, SRC-17, SRC-18, SRC-19, SRC-20;
  KI-REQ-01 (Merge-Funktionen), KI-REQ-08 (strenge Zahlen, totaler IssueString), KI-REQ-09, KI-REQ-14 (HTML).
* **Vektoren:** `metadata-*.json` (außer `metadata-comicinfo-*`, `metadata-prepare.json` → tagging-services), `utils-*.json`, `talker-cleanup_html.json`, `talker-cv-role-titlecase.json`,
  `identify-combine-notes.json`, `gui-dialogs-sequencematcher-ratio.json`, `gui-dialogs-sanitize-title.json`, `gui-dialogs-issue-sort.json`.
* **Hinweis:** Wird von fast allen Modulen statisch benutzt – zuerst IssueString, UnicodeText, StrictNumbers, NaturalPathComparer,
  Clone/Overlay liefern und früh nach `main` mergen.

### 4.2 `core-comicinfo`

* **Dateien:** `src/ComicBaeqqer.Core/Tags/**` (inkl. neu `Tags/Resources/` mit den offiziellen ComicInfo-XSDs 2.0/2.1).
* **Tests:** `tests/ComicBaeqqer.Core.Tests/Tags/`.
* **Implementieren:** `ComicInfoFormat` (SupportedFields, SupportsCreditRole, IsValid, Read, Write, ReadRaw). `MetadataFormatRegistry` ist fertig.
* **Spec:** 01 §5, §6 (verbindlich §6.10 „.NET port notes“); 10 §2.2 (#805, #761, #261, #621, #232/#36, #525, #185, #617).
* **Bugs/Anforderungen:** Spec 01 B-16, B-18 … B-27; SRC-14, SRC-15; KI-REQ-08 (toleranter Leser), KI-REQ-11.
* **Vektoren:** `metadata-comicinfo-*.json`, `metadata-fixtures.json`; Roundtrip-Test für **jedes** Feld, XSD-Validierung.
* **Abhängigkeiten:** core-metadata (`StrictNumbers`, `TextUtil.SplitUrls`, `UnicodeText.RemoveInvalidXmlChars`, `CreditRoles`).

### 4.3 `core-filesystem`

* **Dateien:** `src/ComicBaeqqer.Core/FileSystem/**` außer `FileLocation.cs` (eingefroren).
* **Tests:** `tests/ComicBaeqqer.Core.Tests/FileSystem/`.
* **Implementieren:** `FileAccessPolicy` (Roots validieren, Check/EnsureAllowed/Resolve/ToLocation/ResolveBelow/Display-Pfade,
  Symlinks/Junctions, ADS, Gerätenamen, Nur-Lesen-Roots), `PathLockProvider`, `SafeFileOperations` (Move inkl. Groß-/Klein-
  Umbenennung, CreateFileAtomic, ReplaceFileAtomic, GetUniquePath, Delete), `ComicFileScanner`. `FileEventBus` ist fertig.
* **Spec/Plan:** ARCHITECTURE „Cross-cutting rules“; Plan 02 „Dateisystem-Zugriff“, „Gleichzeitiges Arbeiten“; Spec 02 §1.11,
  §1.13, §1.23; Spec 03 §4.6 (Umbenennen), §4.11 (atomares Anlegen), §7.2 Schritt 1.
* **Bugs/Anforderungen:** Spec 03 B-13; U-18; SRC-07, SRC-10 (ResolveBelow); KI-REQ-02 (atomare Dateioperationen),
  KI-REQ-07, KI-REQ-12 (Pfad-Sperren).
* **Vektoren:** `utils-recursive-filelist.json`, `utils-unique-file.json`, `archives-unique-file.json`. Policy-Tests aus Plan 02
  („..“, absolute Pfade, Symlink/Junction nach außen, Groß-/Kleinschreibung, UNC, ADS, Nur-Lesen-Root).

### 4.4 `core-archives` (inkl. 7-Zip)

* **Dateien:** `src/ComicBaeqqer.Core/Archives/**` inkl. `Archives/SevenZip/**`.
* **Tests:** `tests/ComicBaeqqer.Core.Tests/Archives/` (Testdaten neu unter `TestData/core-archives/`, z. B. aufgezeichnete
  `7z l -slt`-Ausgaben von Windows-7z, Linux-7zz und p7zip, verschlüsselte Archive, RAR5).
* **Implementieren:** `ArchiveDetector`, `ZipArchiver` (atomarer, verifizierter Rewrite, Raw-Copy, Kommentar-Dekodierung),
  `FolderArchiver`, `ComicArchive`/`ComicArchiveFactory` (Capabilities, Seiten, Tags lesen/schreiben/löschen, byte-genaues
  `ReadRawTagBytesAsync`/`WriteRawTagsAsync` für das Rückgängig-Journal, ArchiveInfo-Cache,
  `ExpectedVersion`-Prüfung, Events), `PageList`, `FileHashing`, `ArchiveConverter` (CBZ/CB7, Endung korrigieren, Original erst nach
  Verifikation löschen, `Moved`/`Created` publizieren), `ThumbnailService` (SkiaSharp, LRU-Cache, Invalidierung per Event),
  `SevenZipRunner` (ohne Shell, `ArgumentList`, Standardschalter, Timeout/Abbruch mit Prozessbaum, Exit-Codes/Stderr,
  Semaphor), `SevenZipListParser`, `SevenZipArchiver` (Schreiben 7z/TAR über Temp-Kopie), `ExtractCache` (LRU, Start-Aufräumen
  über MaintenanceService, Zip-Slip- und Größenprüfung).
* **Spec/Plan:** **Plan 01 vollständig**; Spec 03 §3–§7 (ohne die Dateisystem-Teile, Tabelle §7 durch Plan 01 überholt);
  Spec 02 §1.12; Spec 08 §1.15 „Port (fixes)“ des Exports, §4 (Cover); Plan 02 „Thumbnails“.
* **Bugs/Anforderungen:** Spec 03 B-07, B-08, B-10, B-12, B-14, B-15, B-16, B-19 … B-34 (RAR-/7z-Punkte sinngemäß für 7-Zip);
  Spec 01 B-10; U-17; GM-08, GM-10, GM-29; SRC-08 … SRC-13; KI-REQ-02, KI-REQ-10 (in der Fassung von Plan 01), KI-REQ-11,
  KI-REQ-12; Spec 10 §2.1 (#701, #710, #752, #818, #820, #696 …).
* **Vektoren:** `archives-*.json`, `utils-page-name-list.json`; Testdateien `fake_cbr.cbr` (RAR5), Beispiel-CBZ.
  Integrationstests mit echtem 7-Zip werden übersprungen, wenn 7-Zip fehlt (Plan 01 „Tests“).
* **Abhängigkeiten:** core-filesystem (Policy, Sperren, SafeFileOperations, Events), core-comicinfo (`IMetadataFormatRegistry`),
  core-metadata (ApplyDefaultPageList, NaturalPathComparer).

### 4.5 `core-filename-parser`

* **Dateien:** `src/ComicBaeqqer.Core/FilenameParsing/**`.
* **Tests:** `tests/ComicBaeqqer.Core.Tests/FilenameParsing/` (inkl. Fuzz-Test mit 1 s Timeout pro Aufruf).
* **Implementieren:** `FilenameLexer`, `OriginalFilenameParser`, `ComplicatedFilenameParser`, `FilenameParser` (Dispatcher,
  `ExtractMetadata`, Keyword-Tabelle aus `IPublisherRegistry`, Neuaufbau bei `Changed`).
* **Spec:** 04 vollständig (§4 Vektor-Kompatibilität beachten); 02 §1.6; 03 §4.10; 10 §2.4.
* **Bugs/Anforderungen:** FN-01 … FN-18; U-15 (Wörter trennen: dokumentierter No-op oder eigene Lösung); KI-REQ-08 (#639).
* **Vektoren:** `filename-lexer-tokens.json`, `filename-original-parser.json`, `filename-complicated-parser.json`.

### 4.6 `core-templates-renamer`

* **Dateien:** `src/ComicBaeqqer.Core/Templates/**`, `Renaming/**`, `Cbl/**`, `Gtin/**`, `Identifiers/**`.
* **Tests:** `tests/ComicBaeqqer.Core.Tests/Templates/` (für alle genannten Ordner).
* **Implementieren:** `TemplateEngine` (Parse, Render in FileName- **und Value-Modus**, BuildMetadataFields, KnownFieldNames),
  `MetadataTemplateFormatter`, `FileRenamer` (DetermineName, ResolveTarget), `FileNameSanitizer`, `CblTransformer`,
  `GtinValidator`, `ComicVineIdParser` (TryParse, ParseList), `CblReadingListParser` (XXE-sicher; letzte Ausbaustufe, darf bis M5 Stub bleiben).
* **Spec/Plan:** Spec 07 §1 (Renamer, Felder §1.10), §2 (CBL-Transformation), §3 (GTIN); Plan 04 „Auswertung“ (Value-Modus:
  unbekannte Felder sind Fehler, keine Dateinamen-Bereinigung); Plan 05 „Parser für IDs/URLs“; Plan 03 „CBL-Import – Technik“;
  Spec 09 §13 (Feldliste der Vorlagen-Hilfe).
* **Bugs/Anforderungen:** R-1 … R-10, C-1 … C-3, G-1; SRC-05, SRC-06; GD-44 (korrekte Variablen-Doku); KI-REQ-07 (Umbenennen bleibt
  in Roots); Spec 10 §2.5.
* **Vektoren:** `cli-rename-templates.json`, `cli-rename-extra.json`, `cli-formatter-helpers.json`, `cli-cbl-transform.json`,
  `gui-main-gtin.json`.
* **Abhängigkeiten:** core-metadata, core-filesystem (Policy in `ResolveTarget`). Feldnamen der Variablen: `MetadataFieldInfo.TemplateName`.

### 4.7 `online-comicvine`

* **Dateien:** `src/ComicBaeqqer.Online/**` außer `DependencyInjection/`.
* **Tests:** `tests/ComicBaeqqer.Online.Tests/ComicVine/` und weitere neue Unterordner dieses Testprojekts (HTTP per
  `RichardSzalay.MockHttp`, Zeit per `FakeTimeProvider`).
* **Implementieren:** `ComicVineSource` (alle Methoden inkl. `FetchIssuesBySeriesAndNumberAsync` für **mehrere Volumes in einer
  Anfrage** `filter=volume:id1|id2,issue_number:n`, `RefreshCache` = „einmal frisch laden“, `ParseUrl`, `FindIssueId`,
  `FindSeriesId`), `SqliteOnlineCache`, `SlidingWindowRateLimiter`, `RateLimiterRegistry`, `ImageCache`, `SourceUrls`,
  `OnlineCacheMaintenanceService.RunOnceAsync`.
* **Spec/Plan:** Spec 05 vollständig außer §4.3.1/§7.14 (→ core-metadata) und §9 (→ tagging-identify); Plan 05 „Online“;
  Spec 07 §7.3.13 (Quellen-Einstellungen).
* **Bugs/Anforderungen:** T1 … T23, T25 … T29, T35 … T42; SRC-21 … SRC-26; KI-REQ-05, KI-REQ-06, KI-REQ-08 (null-sichere DTOs),
  KI-REQ-11, KI-REQ-14 (Bilder); Spec 10 §2.6.
* **Vektoren:** `talker-comicvine-fixtures.json`, `talker-cache-cases.json`, `talker-fix_url.json`, `talker-urljoin.json`,
  `talker-ratelimit-keys.json`.
* **Abhängigkeiten:** core-metadata (`IssueString`, `TitleText`, `UnicodeText.PyTitle`), core-templates-renamer (`ComicVineIdParser`).

### 4.8 `tagging-identify`

* **Dateien:** `src/ComicBaeqqer.Tagging/Identification/**`.
* **Tests:** `tests/ComicBaeqqer.Tagging.Tests/Identification/`.
* **Implementieren:** `ImageHasher` (Pillow-kompatibel, eigene Lanczos-Skalierung), `IssueIdentifier.IdentifyAsync`
  (klassischer Pfad, Dispatch nach `IdentifierOptions.Scope`), **`IdentifyInVolumesAsync`** (Plan 05: Nummernvergleich über
  IssueString, Cover-Kontrolle, einmaliges Neuladen bei fehlender Nummer, mehrere Volumes in einer Anfrage, Vergleich mit allen
  Covern ohne Nummer, Meldung „Heft #13 nicht in …“), `MapOutcome`, `QuickTagService`.
* **Spec/Plan:** Spec 06 §1 – §4, §6; Plan 05 „Zuordnung der Hefte innerhalb des Volumes“.
* **Bugs/Anforderungen:** ID-B1 … ID-B16, QT-1 … QT-14; SRC-27; GD-25, GD-26 (Hinweise nur für die Suche); KI-REQ-03
  (Fehler pro Kandidat isoliert), KI-REQ-04, KI-REQ-09.
* **Vektoren:** `identify-*.json` (außer `identify-prepare-metadata.json`, `identify-combine-notes.json`), `gui-dialogs-leading-numbers.json`.
* **Abhängigkeiten:** online-comicvine (`IMetadataSourceRegistry`, `IImageCache`), core-archives (`IComicArchive`), core-metadata.

### 4.9 `tagging-services`

* **Dateien:** `src/ComicBaeqqer.Tagging/Services/**`, `Batch/**`, `Settings/**`.
* **Tests:** `tests/ComicBaeqqer.Tagging.Tests/Services/` (auch für Batch und Einstellungen).
* **Implementieren:** `TaggingService` (ReadLocalMetadata, **SaveMetadata inkl. bestätigter Konvertierung von CBR**
  über `IArchiveConverter` mit `TaggingContext.ConversionTarget/DeleteOriginalAfterConversion`, Prüfung „zwischenzeitlich geändert“,
  FetchAndMerge, ApplyMatch, **AutoTagFile** mit Scope Auto/FixedVolumes/FromExistingTags und `FolderVolumeIds`, RemoveTags,
  CopyTags), `MetadataPreparer`, alle Batch-Operationen (`AutoTag`, `Rename` inkl. Preview und `Moved`-Events, `Convert`,
  `RemoveTags`, `CopyTags`, `ParseFilenames`, `ApplyCbl`, `ApplyMatches`), `JsonSettingsStore` (tolerant laden, validieren,
  atomar speichern, Geheimnisse über `ISecretProtector`).
* **Spec/Plan:** Spec 06 §4 – §5; Spec 07 §6 (CLI → Batch-Operationen, §6.14 Zuordnung), §7 (Einstellungen); Spec 09 §5, §7,
  §9, §10 (nur die Logik); Plan 01 „Schreiben in CBR“; Plan 02 „Gleichzeitiges Arbeiten“; Plan 05 (Dispatch, Zuordnung pro Ordner).
* **Bugs/Anforderungen:** CLI-2 … CLI-22; GD-13 … GD-15, GD-20, GD-22 … GD-27, GD-29 … GD-33 (Logik); GM-06, GM-17, GM-18
  (Logik); SRC-01 … SRC-04; KI-REQ-01, KI-REQ-03, KI-REQ-04, KI-REQ-11, KI-REQ-12 (Einstellungs-Snapshots), KI-REQ-13.
* **Vektoren:** `identify-prepare-metadata.json`, `metadata-prepare.json`, `identify-combine-notes.json`, `gui-dialogs-publisher-filter.json`.
* **Abhängigkeiten:** fast alle Core-/Online-Verträge, tagging-identify (`IIssueIdentifier`, `IQuickTagService`).

### 4.10 `tagging-data`

* **Dateien:** `src/ComicBaeqqer.Tagging/Index/**`, `Projects/**`, `Volumes/**`.
* **Tests:** `tests/ComicBaeqqer.Tagging.Tests/Data/` (enthält bereits den Schematest von `AppDatabaseSchema`; darf erweitert werden).
* **Implementieren:** `MetadataIndex` (Tabelle `metadata_index`, Gültigkeit über Größe+mtime, Lesefehler speichern, CV-Issue-/
  Series-IDs über `IMetadataSource.FindIssueId/FindSeriesId`, Event-Abo), `MetadataIndexingService` (Prioritäten, max. N parallel
  aus `AppSettings.Explorer.IndexParallelism`, Abbruch pro Aufrufer, `Indexed`-Event), `ProjectStore` (Sichtbarkeit
  Besitzer/geteilt, Duplikate über `path_key`, Platzhalter, Reihenfolge, Status, `MoveFileAsync` per Event-Abo, Relocate, CSV),
  `ReadingListMatcher` (letzte Ausbaustufe), `VolumeAssignmentStore`.
* **Spec/Plan:** Plan 02 „Metadaten-Index“; Plan 03 „Speicherung“, „Dienste“, „Fehlende Dateien“, „Import/Export“, „CBL-Import –
  Zuordnung“; Plan 05 „Gemerkte Zuordnungen“; DDL: `AppDatabaseSchema`.
* **Bugs/Anforderungen:** KI-REQ-04 (Projektstatus), KI-REQ-09 (`series_norm`), KI-REQ-12; Spec 10 #187, #19 (fehlende Dateien).
* **Abhängigkeiten:** core-archives (`IComicArchiveFactory`), core-filesystem, core-metadata, online-comicvine (ID-Erkennung),
  core-templates-renamer (`ReadingList`-Modelle).

### 4.11 `bulk-edit`

* **Dateien:** `src/ComicBaeqqer.Core/BulkEdit/**`, `src/ComicBaeqqer.Tagging/BulkEdit/**`.
* **Tests:** `tests/ComicBaeqqer.Core.Tests/BulkEdit/`, `tests/ComicBaeqqer.Tagging.Tests/BulkEdit/`.
* **Implementieren:** `BulkEditEvaluator` (rein, ohne I/O: Reihenfolgen, `{n}`/`{n:03}`/`{total}`/Feldvariablen = alter Wert/
  `{fn.*}`/`{filename}`/`{ext}`/`{folder}`/`{share}`, Modi laut `FieldEditModes`, strenge Prüfung), `BulkEditService` (Preview mit
  `Inputs`, Apply als Batch über `ITaggingService.SaveMetadataAsync`, Journal vor dem Schreiben), `UndoJournal`
  (`<DataDirectory>/undo/<jobId>/`, byte-genaue Originale, Rückfrage bei zwischenzeitlicher Änderung, Aufräumen nach
  `AppSettings.BulkEdit`), `BulkEditPresetStore` (Tabelle `bulk_edit_presets`), `BulkEditDisplay.Summarize`.
* **Spec/Plan:** **Plan 04 vollständig**; Spec 07 §1 (Template-Syntax, über `TemplateEngine` im Value-Modus).
* **Bugs/Anforderungen:** SRC-06 (unbekannte Variable = Fehler), SRC-16 (strenge Zahlen); Feature #23/#757; KI-REQ-01 (explizite
  Werte gewinnen), KI-REQ-02, KI-REQ-03, KI-REQ-04.
* **Abhängigkeiten:** core-templates-renamer (`TemplateEngine`), core-filename-parser (`FilenameInfo`), core-metadata,
  tagging-services (`ITaggingService`), core-archives (Capabilities).

### 4.12 `web-explorer-editor`

* **Dateien:** `src/ComicBaeqqer.Web/Components/Layout/**`, `Components/Pages/**`, `Components/Shell/**` (inkl.
  `FolderPickerDialog`), `Components/Editor/**` (inkl. `BulkEditor`, `CreditEditorDialog`, `PageListEditor`, `CoverViewer`),
  `Components/Jobs/**`; `Services/IFileBrowserService.cs`, `Services/IFileSet.cs` (FolderFileSet, FileSetFactory),
  `Services/IJobService.cs`, `Services/JobService.cs`, `Services/IUiDialogService.cs`, `Services/IWorkspace.cs`,
  `Services/IWorkspaceActions.cs`, `Services/SupportServices.cs`; `Endpoints/ImageEndpoints.cs`; `Logging/**`; `wwwroot/**`.
* **Tests:** `tests/ComicBaeqqer.Web.Tests/Explorer/` (bUnit + WebApplicationFactory).
* **Implementieren:** Drei-Spalten-Layout, Freigaben-Baum, Explorer-Seite mit Breadcrumb/Zurück/Vor/Filter/„Unterordner
  einbeziehen“/Liste+Kacheln, `FileList` (virtualisiert, Spalten, natürliche Sortierung, Mehrfachauswahl, Tastatur, in
  Projekten zusätzlich Spalte Ordner, Gruppierung, eigene Reihenfolge per Drag & Drop, Projektstatus + Filter, Drag-Quelle),
  `FileBrowserService`, `FolderFileSet` (Watcher, Indexierung, Events), `WorkspaceState` (Auswahl, Dirty, Formate,
  Zielprojekt, Speichern mit Konflikt- und Konvertierungsfrage), `WorkspaceActions` (alle Toolbar-Aktionen → Dialoge über
  `IDialogLauncher` → Jobs; Projekt-Jobs mit `ProjectId`), Metadaten-Editor (Tabs, Validierung, nicht unterstützte Felder grau),
  **Massenbearbeitungsmodus** (`BulkEditor`: ‹verschiedene›, Feldmodi, {x}-Menü, Zähler-Optionen, Vorlagen laden/speichern),
  Cover-/Seitenansicht, Seitenliste, Mitwirkende, `JobService` (+ Status in Projekte schreiben, Rückgängig-Knopf),
  Jobs-/Protokollseite, Bild-Endpunkte, `UiDialogService`, `DataProtectionSecretProtector`.
* **Spec/Plan:** ARCHITECTURE „UI“; **Plan 02 vollständig**; Plan 03 (Listenfunktionen in Projekten, Strg+P); Plan 04
  (Bedienung 1–3, 5, 6 im Editor/Jobs); Spec 08 vollständig (außer §8 Export-Dialog → web-dialogs-projects); Spec 03 §6 „Port“
  (Endpunkte); Spec 09 §0, §5 „Port requirements“/§8 (Jobs statt Fortschrittsdialog).
* **Bugs/Anforderungen:** GM-01 … GM-42 außer GM-08, GM-10 (→ core-archives) und Logik von GM-06/GM-17/GM-18 (→ tagging-services);
  KI-REQ-03, KI-REQ-04 (UI-Aktionen nur nach Status), KI-REQ-06 (sichtbares Warten), KI-REQ-07 (Endpunkte prüfen jede Anfrage),
  KI-REQ-12 (`InvokeAsync`, keine geteilten Zustände).
* **Vektoren:** `gui-main-*.json`.

### 4.13 `web-dialogs-projects`

* **Dateien:** `src/ComicBaeqqer.Web/Components/Dialogs/**` (inkl. `BulkEditPreviewDialog`), `Components/Projects/**` (inkl.
  `ProjectPage`, `ProjectsPanel`, `AddToProjectDialog`, `ImportReadingListDialog`), `Components/Settings/**` (inkl.
  `SettingsPage` und aller Tabs); `Services/Projects/**` (`ProjectFileSet`).
* **Tests:** `tests/ComicBaeqqer.Web.Tests/Dialogs/`.
* **Implementieren:** Online-Suche (Serien → Ausgaben, Feld „Volume-ID / URL“ und Issue-ID, `SeriesOnly` für „Volume suchen …“),
  Ausgaben- und Trefferauswahl, Auto-Tag-Start mit **Suchbereich** (Automatisch / bestimmte Volumes mit Bestätigungskarte /
  aus vorhandenen Tags, Tabelle pro Ordner, „für diesen Ordner/dieses Projekt merken“ über `IVolumeAssignmentStore`),
  Auto-Tag-Prüfung, Umbenennen-Vorschau, Export/Konvertieren, „Datei konvertieren?“, Vorschau Massenbearbeitung (Live-Neuberechnung
  mit `BulkEditEvaluator` über `BulkEditPreview.Inputs`), Vorlagen-Hilfe, Einstellungsseite mit allen Tabs (inkl. 7-Zip-Status
  und „Erneut prüfen“, Cache leeren), Projekte-Bereich (Liste, Neu/Umbenennen/Duplizieren/Löschen, aktives Zielprojekt, Drop-Ziel),
  Projektseite (Kopf, CSV-Export, fehlende Dateien), `ProjectFileSet`, Leseliste-Import (letzte Ausbaustufe, darf bis M5 Stub bleiben).
* **Spec/Plan:** Spec 09 §1 – §4, §6, §9, §10, §11 – §13 (UI-Teile), Spec 08 §8 (Export-Fenster); Plan 01 (Konvertierungsfrage,
  Einstellungen); Plan 03 (Bedienung, Projektansicht, CBL-Import-Dialog); Plan 04 §4 (Vorschau) und §7 (Vorlagen-Verwaltung);
  Plan 05 (Auto-Tag-Dialog, Online-Suche).
* **Bugs/Anforderungen:** GD-01 … GD-12, GD-16 … GD-19, GD-21, GD-28, GD-34 … GD-46 sowie die UI-Seite von GD-13 … GD-33;
  KI-REQ-04, KI-REQ-06 (Rate-Limit-Anzeige), KI-REQ-09 (nie leere Suche).
* **Vektoren:** `gui-dialogs-*.json` (im Web-Testprojekt).

---

## 5. Zuordnung der Querschnittsanforderungen (KI-REQ, Spec 10 §4)

| KI-REQ | Hauptverantwortlich | Mitwirkend |
|---|---|---|
| 01 Merge-Reihenfolge | core-metadata (`MetadataMerger.Compose`) | tagging-services, bulk-edit |
| 02 Atomar + verifiziert schreiben | core-archives | core-filesystem (`SafeFileOperations`), bulk-edit (Journal) |
| 03 Fehler pro Datei isolieren | tagging-services | bulk-edit, tagging-identify, web-explorer-editor (Jobs) |
| 04 Expliziter Status | tagging-services | tagging-identify, tagging-data (Projektstatus), beide Web-Module |
| 05 Cache | online-comicvine | – |
| 06 Rate-Limit | online-comicvine | web-explorer-editor / web-dialogs-projects (Anzeige, Abbruch) |
| 07 Dateisystem-Sicherheit | core-filesystem | core-archives (Zip-Slip), core-templates-renamer (Umbenennen), web-explorer-editor (Endpunkte) |
| 08 Robustes Parsen | core-metadata | core-comicinfo, core-filename-parser, online-comicvine |
| 09 Unicode-Normalisierung | core-metadata | online-comicvine, tagging-identify, tagging-data |
| 10 Archivunterstützung (Plan 01) | core-archives | tagging-services (Konvertierung beim Speichern), web-dialogs-projects (Rückfrage) |
| 11 Fehlermeldungen mit Datei und Grund | alle | – |
| 12 Nebenläufigkeit | core-filesystem (Sperren) | web-explorer-editor (JobService), tagging-services (Snapshots) |
| 13 Robuste Konfiguration | tagging-services (`JsonSettingsStore`) | – |
| 14 HTML und Bilder | core-metadata (HTML), online-comicvine (Bilder) | – |

---

## 6. Wo welche Anforderung der Pläne im Grundgerüst steckt

| Plan | Verträge |
|---|---|
| 01 7-Zip | `SevenZipOptions` (`ComicBaeqqer:Tools:SevenZip`), `ISevenZipRunner`/`SevenZipStatus`, `SevenZipListParser`, `SevenZipArchiver`, `IExtractCache`, `ArchiveCapabilities`, `OperationStatus.Unsupported`, `ConversionTargetFormat`, `ArchiveSettings.ConversionTargetFormat/DeleteOriginalAfterConversion`, `IArchiveConverter`, `TaggingContext.AllowConversion/ConversionTarget/DeleteOriginalAfterConversion`, `ConversionConfirmDialog`, Settings-Tab „Archive & 7-Zip“, `MaintenanceService` (Cache-Aufräumen) |
| 02 Explorer | `IFileAccessPolicy.Resolve/ToLocation`, `FileLocation`, `FileVersion`, `IFileBrowserService`, `IFileSet`/`FolderFileSet`/`FileEntry`, `IFileSetFactory.CreateFolderSet(includeAllFiles)` („andere Dateien einblenden“), `IWorkspace`, `IMetadataIndex`/`IIndexingQueue`, `IThumbnailService`, `/api/thumb`/`/api/page`, `IPathLockProvider`, `WriteTagsOptions.ExpectedVersion`, `ExplorerSettings` |
| 03 Projekte | `IProjectStore`/`Project`/`ProjectItem`/`ProjectPlaceholder` (item_id, Platzhalter, owner/shared), `IProjectStore.Changed` (andere Sitzungen aktualisieren), `IUserContext.GetProjectOwnerAsync` (Besitzer nur mit Anmeldung), Batch-Status `Skipped`/„missing“ für fehlende Dateien, `ProjectFileSet`, `IFileEventBus` (+ `FileEventSubscriberActivator`), `JobRequest.ProjectId`, `IWorkspace.TargetProjectId`, `AddToProjectDialog`, `ImportReadingListDialog`, `CblReadingListParser`, `IReadingListMatcher`, `AppDatabaseSchema.Projects` |
| 04 Massenbearbeitung | `BulkEditSpec`/`FieldEdit`/`CounterOptions`/`FieldEditModes`, `BulkEditEvaluator`, `TemplateEngine` (Value-Modus), `IBulkEditService`/`BulkEditPreview.Inputs`, `IUndoJournal` (+ `IComicArchive.ReadRawTagBytesAsync/WriteRawTagsAsync`), `IBulkEditPresetStore`, `BulkEditDisplay`, `MetadataFieldInfo`, `JobSnapshot.CanUndo`, `IWorkspaceActions.BulkEditAsync/UndoJobAsync` |
| 05 Volume-ID | `ComicVineIdParser`, `IdentifierOptions.Scope/VolumeIds/RequireCoverConfirmation/CompareAllCoversWhenNoNumber`, `IIssueIdentifier.IdentifyInVolumesAsync`, `IMetadataSource.FetchSeriesAsync/FetchIssuesInSeriesAsync(RefreshCache)/FetchIssuesBySeriesAndNumberAsync(ids[])/FindSeriesId`, `AutoTagOptions.Scope/VolumeIds/FolderVolumeIds`, `IVolumeAssignmentStore`, `AutoTagStartRequest/Result`, `OnlineSearchRequest.SeriesOnly`, `IndexEntry.SourceSeriesId` |

`comicbaeqqer.db` (eine Datenbank, getrennt von `cache.db`): Infrastruktur `AppDatabase` (WAL, kurzlebige Verbindungen,
Versionierung pro Komponente in `schema_versions`), Schema Version 1 in `AppDatabaseSchema` für die Komponenten
`metadata-index` (tagging-data), `projects` (tagging-data), `volume-assignments` (tagging-data) und `bulk-edit-presets` (bulk-edit).

---

## 7. Offene Punkte

* **Umbenennung in ComicBäqqer (Plan 06):** erfolgt direkt nach diesem Grundgerüst-Review und **vor** dem Anlegen der
  Modul-Worktrees. Alle Pfade, Namespaces und Dateinamen in diesem Dokument gelten danach sinngemäß mit `ComicBaeqqer`.
* **Modulübergreifende UI-Absprachen (ohne eigenen Typ):** Drag & Drop aus der Dateiliste auf ein Projekt überträgt
  `IWorkspace.Selection` (FileList wählt die gezogene Zeile vorher aus, ProjectsPanel liest beim Drop die Auswahl und ruft
  `IProjectStore.AddFilesAsync`). Projekt-Jobs schreiben den Status mit dem Ort von `NewPath ?? Path` zurück.

* **7-Zip-Testfixtures:** Auf dem Entwicklungsrechner des Grundgerüsts ist kein 7-Zip installiert; aufgezeichnete
  `7z l -slt`-Ausgaben (Windows 7z, Linux 7zz, p7zip, verschlüsselt, RAR5, Umlaute) muss core-archives erzeugen und unter
  `tests/ComicBaeqqer.Core.Tests/TestData/core-archives/` ablegen. Die CI braucht 7-Zip für die Integrationstests (Windows und
  Linux-Container, Plan 01 „Entscheidungen“).
* **ISO-Code-Daten** (`iso_639-3.json`, `iso_3166-1.json`, LGPL-2.1) sind nicht im Repository: core-metadata nutzt
  `CultureInfo`/`RegionInfo` (Entscheidung im Code kommentieren). Die **ComicInfo-XSDs** 2.0 und 2.1 liegen seit 15.10.2026
  unter `src/ComicBaeqqer.Core/Tags/Resources/` (eingebettet).
* **7-Zip für die Entwicklung:** siehe Plan 01 „Welche 7-Zip-Variante?“ (`tools/7zip/`, Umgebungsvariable `COMICBAEQQER_TEST_7Z`).
* **Plan 02, offene Fragen an den Auftraggeber:** Größe der größten Ordner (Virtualisierung reicht vermutlich) und Netzlaufwerke
  (Rechte des Dienstkontos) – betrifft Betrieb, nicht die Verträge.
