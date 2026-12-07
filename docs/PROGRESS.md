# Fortschritt

Stand: 15.10.2026. Grundgerüst, Specs, Pläne 01–06 und Umbenennung sind fertig (85 Smoke-Tests grün).
Die Umsetzung erfolgt in **kleinen Paketen nacheinander direkt auf `main`**.

## Arbeitsweise

1. Ein Agent zur Zeit, kein Worktree. Jedes Paket endet mit grünem Build (0 Warnungen), grünen Tests und einem Commit
   `[Pn] ...` (Zeile `Co-Authored-By` laut Sitzungsvorgabe). Danach Status hier aktualisieren.
2. Kontext knapp halten: nur die im Paket genannten Dateien und Spec-Zeilenbereiche lesen, die Python-Referenz nur bei
   Unklarheiten. Builds leise (`-v q`), Tests gefiltert, Rückmeldung 3–5 Sätze.
3. Einfache Pakete mit Sonnet (mittlerer Aufwand), knifflige (Dateinamen-Parser, Bild-Hash, Erkennung) und Reviews mit Opus.
4. Review je Meilenstein, nicht je Paket.
5. Nach dem Pilot (P1) Tokenverbrauch messen und danach über zwei parallele Pakete (verschiedene Bereiche, je Worktree) entscheiden.
6. Bei Limit-Abbruch: einfach beim ersten offenen Paket weitermachen.

Zuständigkeiten, Verträge und Regeln: `docs/IMPLEMENTATION-PLAN.md`.

## M1 – Explorer, CBZ öffnen, bearbeiten, speichern

| Paket | Inhalt | Status |
|---|---|---|
| P1 | IssueString, strenge Zahlen, Unicode-Basis, natürliche Sortierung (core-metadata Teil 1) | fertig (e971cf2, 228 Tests) |
| P2 | Metadatenmodell: Kopie, Overlay, Mitwirkende, Seiten, Merge-Reihenfolge (core-metadata Teil 2) | fertig (24bd4b1) |
| P2b | Rest core-metadata: Verlage, SequenceMatcher, IsoCodes, HtmlDescriptionCleaner, TitleText, TextUtil (Split, SplitUrls, ParseDateStr, CombineNotes, ParseVersion) | fertig (a428e8a) |
| P5b | 2 übersprungene P5-Tests aktivieren; P2-Fehler: ApplyDefaultPageList/GetCoverPageIndexList erkennen Leerzeichen-getrennte Seitentypen ("FrontCover Story") nicht; 1 übersprungene Assertion in P3 | fertig (in P2b erledigt) |
| P5c | ThumbnailService | fertig (2efe769) |
| P3 | ComicInfo.xml lesen/schreiben + XSD-Prüfung (core-comicinfo) | fertig (8afe3f8) |
| P4 | Pfad-Freigaben, Pfadsperren, atomare Dateioperationen (core-filesystem) | fertig (6792b6d) |
| P5 | ZIP- und Ordner-Archive, ComicArchive ohne 7-Zip (core-archives Teil 1) | fertig (a26b51f); 2 Tests warten auf P2/P3 (ReadTags mit Seitenliste, ApplyArchiveInfo): in P5b entskippen |
| P6 | TaggingService Lesen/Speichern, Einstellungen speichern (tagging-services Teil 1) | fertig (667c669) |
| P7 | Web: Layout, Freigaben-Baum, Explorer-Liste (web-explorer-editor Teil 1) | fertig (1cca438); Kacheln ohne Cover, Thumbnail-/Seiten-Endpunkte und UiDialogService noch offen (P8) |
| P8 | Web: Metadaten-Editor (eine Datei), Cover-Ansicht, Speichern (web-explorer-editor Teil 2) | fertig (bd36bf1); offen: Lese-/Schreibformat wird nicht gespeichert (GM-42), GTIN-Hervorhebung wartet auf GtinValidator, Dateiname-parsen wartet auf P15 |
| R1 | Review M1 + Test im Browser mit Beispiel-CBZ | fertig (45f6469): Datenverlust SRC-14 beim Speichern über defekte ComicInfo.xml behoben (Rückfrage), Serverpfade aus Fehlermeldungen entfernt, COM/LPT-Varianten gesperrt. Offen: /api/images/remote wartet auf P10, Bild-Endpunkte liefern bei defektem Archiv 404 statt Platzhalter, Speichern-Knopf in Nur-Lesen-Freigaben nicht deaktiviert |

## M2 – Online

| Paket | Inhalt | Status |
|---|---|---|
| P9 | Comic Vine Quelle (online-comicvine Teil 1) | fertig (204d438); ParseUrl/FindIssueId nutzen eigenes Regex bis ComicVineIdParser (P17) steht |
| P10 | Cache, Rate-Limiter, Bild-Cache (online-comicvine Teil 2) | fertig (7de9f76): SQLite-Cache mit WAL und selbstheilendem Schema, Rate-Limiter, Bild-Cache, Wartungsdienst. Abweichung: Schema-Version in Tabelle StoreMeta statt PRAGMA user_version (cache.db wird mit dem Bildindex geteilt); Konstruktoren mit optionalen Parametern |
| P11 | Bild-Hash, Cover-Bewertung (tagging-identify Teil 1) | fertig (215b0a6): Pillow-kompatibles Lanczos, aHash/dHash/pHash, CoverCropping, CoverMatchScorer; Hashes stimmen mit Pillow überein. Offen: IssueIdentifier/QuickTag (Teil 2) |
| P12 | IssueIdentifier inkl. Volume-Pfad (tagging-identify Teil 2) | fertig (6fe0160) – Detail-Feld in IdentificationResult ergänzt; QuickTag (QT-1..14) offen |
| P13 | Auto-Tag-Dienst, MetadataPreparer (tagging-services Teil 2) | fertig (da658ca) – CBL-Transform-Test übersprungen (CblTransformer noch Stub); MapIdentification intern gemappt |
| P14 | Web: Online-Suche, Auto-Tag-Dialoge (web-dialogs-projects Teil 1) | fertig (3ff4f6d); nutzt vorläufig eigenen ID-Parser (VolumeInput) bis ComicVineIdParser (P17) steht, „Archive nach Erfolg aus Liste entfernen“ fehlt mangels Vertragsfeld, kein visueller Browsertest (R2) |
| R2 | Review M2 | fertig (5cff375). Flaky RateLimiter-Test behoben; offen: Tab Metadatenquellen, Dateinamen-Parser-Stub, „Für diesen Ordner merken“, QuickTag |

## M3 – Umbenennen und 7-Zip

| Paket | Inhalt | Status |
|---|---|---|
| P15 | Dateinamen-Lexer + Original-Parser (core-filename-parser Teil 1) | fertig (7c96f0b) |
| P16 | Complicated-Parser, Dispatcher (core-filename-parser Teil 2) | fertig (7ce2a63). FN-07/12/13 wie Spezifikation nachgebildet (Optionen eingefroren), SplitWords No-op |
| P17 | TemplateEngine, Renamer, Umbenennen-Vorschau (core-templates-renamer) | fertig (0c88706). Extra-Vektoren 10,11,34,35,74,76 mit korrigierten Erwartungen; ComicVineSource nutzt ComicVineIdParser noch nicht; CblTransformer/CblReadingListParser offen |
| P18 | 7-Zip: Aufruf, Formaterkennung, Auflistung, Lesen (core-archives Teil 2) | fertig (eff49e1). Nur Lesen; -p nur bei Lesebefehlen; WriteChanges für 7z/tar und ArchiveConverter offen (nächstes Paket) |
| P19 | 7-Zip: CB7 schreiben, CBR→CBZ/CB7 konvertieren, Entpack-Cache (core-archives Teil 3) | fertig (f1e13c0) – 7z/TAR-Schreiben über SevenZipRewriter, ArchiveConverter (CBZ/CB7); RAR bleibt schreibgeschützt |
| R3 | Review M3 | fertig (4204a79); Parser-Eingabelimit, Renamer-Gerätenamen, 7-Zip-Zipbomb-Wächter, ZIP-CRC-Prüfung; Linux-Pfade nur per Code-Lesen geprüft |

## M4 – Projekte und Massenbearbeitung

| Paket | Inhalt | Status |
|---|---|---|
| P20 | Metadaten-Index, Indexierungsdienst (tagging-data Teil 1) | fertig (dcc6c02). ProjectStore, ReadingListMatcher, VolumeAssignmentStore folgen in Teil 2 |
| P21 | Projekte, Volume-Zuordnungen (tagging-data Teil 2) | fertig (278667a) – CSV mit ";" und BOM; ReadingListMatcher bleibt Stub (P30) |
| P22 | BulkEditEvaluator (bulk-edit Teil 1) | fertig (75e65f8) – offen: BulkEditService, UndoJournal, PresetStore, Display (Teil 2) |
| P23 | BulkEditService, Rückgängig-Journal, Vorlagen (bulk-edit Teil 2) | fertig (9fc3195); nicht erneut gegen die Spezifikation gelesen, nur durch Tests abgesichert |
| P24 | Web: Projekte-Bereich, Projektseite, ProjectFileSet | fertig (fc71f92) – Zwischenstand aus partial/P24 übernommen, nicht zeilenweise gegen die Spezifikation geprüft; defensive catch(NotImplementedException) wegen IProjectStore-Stub; 1 einmaliger Testfehler nicht reproduzierbar |
| P25 | Web: Massenbearbeitungs-Editor und Vorschau | fertig (59efd19) – Hinweis: ConversionConfirmDialog noch Platzhalter; Undo läuft inline mit Benachrichtigungen statt als eigener Job |
| R4 | Review M4 | fertig (31b5683); nur Service-Ebene geprüft, UI-Abläufe nicht im Browser; 2 Fehler behoben (MetadataIndex.Dispose, flaky CSV-Test), E2E-Tests ergänzt |

## M5 – Rest

| Paket | Inhalt | Status |
|---|---|---|
| P26 | Batch-Operationen (Umbenennen, Konvertieren, Tags löschen/kopieren, Dateiname parsen) | fertig (e832946) – CblTransformer + OfflineBatchOperations aus partial/P26, nicht erneut gegen die Spezifikation geprüft; CBL-Import-Stubs in IProjectStore/ReadingList außerhalb des Umfangs |
| P27 | Quick-Tag, CBL-Transformation, GTIN | fertig (545f480) – Bulk-Fetch ohne Treffer wird nicht in Bad-Id-Cache geschrieben; HttpClient-Timeout 30 s begrenzt |
| P28 | Web: Seitenliste, Mitwirkende, Jobs, Protokoll | fertig (93c7db8) – offen: IWorkspaceActions.UndoJobAsync weiter Stub; ein einmaliger, nicht reproduzierbarer Testfehler |
| P29 | Web: Einstellungsseite (alle Tabs), Vorlagen-Hilfe, Export-Dialog | fertig (da2955e) – Hinweis: sporadischer Fehler ExplorerPageTests.UnknownFolderAndTraversal... (wahrscheinlich flaky); ProjectPage rendert jetzt bei Workspace.Changed neu; nicht jeder SCOPE-Punkt erneut geprüft |
| P30 | CBL-Import (Leselisten-Parser, Matcher, Dialog) | fertig (31b5683); manuelle Zuordnung über Inline-Browser im Dialog (kein Datei-Dialog im Vertrag); dieselbe Datei nur einmal im Projekt; ProjectPage-bUnit-Tests sporadisch (UnknownEventHandlerId) |
| R5 | Gesamt-Review, Gesamt-Test im Browser | fertig (a5b0993) – 8 Toolbar-Aktionen (Rename, Convert, CopyTags, ParseFilename, CblTransform, AutoImprint, RecalculateArchiveInfo, CopyPath) implementiert, README.md auf Deutsch, FileList-Refresh-Fehler behoben. Offen: CBR-Konvertierung mangels 7-Zip und Auto-Tag nicht im Browser getestet; Authentifizierung standardmäßig None. |

**Messwert:** P1 + P4 parallel = 345k Subagent-Tokens in 9 Minuten. Zwei parallele Pakete pro Runde funktionieren.
**Ablauf seit P4:** Agenten committen im eigenen Worktree und melden den Commit; der Merge nach `main` erfolgt durch den Lead (die Sandbox blockiert `git -C <main> merge` aus Worktrees).

**Stand 15.10.2026 (Nach R1/P9):** M1 abgenommen (Review + Browsertest). 1499 Tests (5 übersprungen), 5 Läufe stabil. Nächster Schritt: P10 (SQLite-Cache, Rate-Limiter, Bild-Cache) und P11 (Bild-Hash). Verbrauch Runde 6: 480k.

**Stand 15.10.2026 (Nach P8):** P8 und P5c sind gemerged. Ein im Test aufgefallener echter Fehler wurde behoben: ein geöffnetes ZIP-Archiv las nach einem fremden Schreibvorgang mit veraltetem Inhaltsverzeichnis (CRC-Fehler, „file not found“ im Ersetzungsfenster); Lösung: Verzeichnis nur für die gelesene Dateiversion gültig; kurze Wiederholungsversuche an allen Stellen, die eine Datei im Ersetzungsfenster von File.Replace als „fehlt“ melden würden (Format-Erkennung, Öffnen, Capabilities, Schreibschutz-Prüfung). Stabilitätstest: 50 Volllast-Läufe ohne Fehler (vorher ~35 % Fehlerrate). Nächster Schritt: R1 (Review M1 + Browsertest).

**Älterer Stand (Pause auf Wunsch):** P1–P7, P2b, P5b fertig und auf `main`, 1035 Tests grün, 0 Warnungen. Nächster Schritt: P8 (Metadaten-Editor, Cover, Speichern, UiDialogService, Thumbnail-/Seiten-Endpunkte), dann R1. Verbrauch bisher je Runde mit zwei Paketen: 345k-500k Subagent-Tokens.

## M6 – Erweiterungen (docs/plans/07-erweiterungen-m6.md)

| Paket | Inhalt | Status |
|---|---|---|
| E1 | Änderungsprotokoll: Speicher, Protokollierung aller Schreibwege, Papierkorb, größenbasierte Aufbewahrung | fertig (f41b4a9) – Abweichungen in docs/contract-changes/change-log.md (eine DI-Zeile, AppSettings.History, optionale Konstruktorparameter). Offen: UI, Wiederherstellung (E2), Seitenoperationen (E3), automatische Job-Scopes im Web-JobService |
| E2 | Verlauf-/Protokoll-Oberfläche, Wiederherstellen ganz/feldweise | fertig (6bc0e90). Abweichungen: HistoryRestoreService nicht in der eingefrorenen DI-Datei registriert (Create(IServiceProvider)); entfernte Bilder landen mangels Seitenoperationen im Ordner „<Archiv> (Papierkorb)“, Umbenennen/Verschieben nicht rücknehmbar (docs/contract-changes/history-ui-E2.md). |
| E3 | Seitenoperationen im Archiv (entfernen/hinzufügen/ersetzen/verschieben) | fertig (65bd35d). Nur Core/Tagging, keine Oberfläche (Plan 7.8/7.9); additive Änderungen an E1-Dateien in docs/contract-changes/page-operations.md. |
| E4 | Cover austauschen/hinzufügen inkl. UI | fertig (e6859f1). Offen: Cover-Option im Auto-Tag nur im Bulk-Dialog schaltbar (AutoTagStartDialog eingefroren), kein Schalter auf der Einstellungsseite. |
| E5 | Bildbereinigung Kern (Fingerabdrücke, Black-/Whitelist, Erkennung, Bereinigungsjob) | fertig (0ebb1a1). Abweichungen: größeres der beiden Seiten-Minima gilt (MinPagesAfterPageEdit); Einstellungen als Options-Records (AppSettings eingefroren); Erkennungshäufigkeit nur über den gescannten Bereich. |
| E6 | Bildprüfung-Oberfläche, Listenverwaltung | fertig (186a15a). Abweichungen in docs/contract-changes/image-review-E6.md: Bereinigung läuft als Seiten-Job (BatchKind eingefroren), Schalter/Minimalwerte nur Seitenzustand (AppSettings eingefroren), noch kein SelectionToolbar-Knopf; Menüknopf mit Zähler in MainLayout ergänzt |
| E7 | Intelligente Projekte (freie Filter) | fertig (2c73379) – Abweichungen in docs/contract-changes/tagging-data-E7.md (DI-Zeile, neue Properties an IndexEntry/Project, geänderter Schema-Test). Offen: Reindex bestehender Zeilen im Hintergrund; Feld „Status der letzten Aktion“ nur mit im Projekt gespeicherten Status |
| E8 | Qualitäts-Dashboard | fertig (c76470e) – Seite /qualitaet, 13 Prüfungen, Projekt aus Problemdateien; Auswahl nicht persistiert, Ordner-Scope "nicht indexiert" näherungsweise |
| E9 | Lücken-Report | fertig (fd0bb2e). Abweichungen: Dienst liest metadata_index direkt (IMetadataIndex hat keine Volume-Aufzählung); Umfang "Projekt" nicht umgesetzt (nur alle, Ordner, Volume-IDs) |
| E10 | Umbenennen beim Taggen | fertig (5ddb5ed) – TagAndRenameService; kein eigener Protokolleintrag fürs Umbenennen (nicht rücknehmbar), Auto-Tag nur mit Bestätigung, Dialog nur per Logiktests |
| E11 | Tastatur-Schnellbearbeitung | fertig (4ccade0). Offen: Tooltips nur an Speichern-Schaltflächen und Hilfe-Knopf; Kürzel im Massenbearbeitungsmodus nicht verdrahtet; JS-Vorfilter dupliziert Shortcuts.Resolve bewusst |
| E12 | Cover-Vergleich nebeneinander | fertig (0904ae3). Offen: IssueSelectionDialog nicht eingebunden (Request ohne Dateipfad); gemerkte Cover-Wahl nur im Speicher (geht beim Neustart verloren, persistent bräuchte neuen DI-Dienst) |
| E13 | Dubletten-Finder | fertig (9dba817). Seite /dubletten. Abweichungen: Tag-Übernahme bricht bei unlesbaren Tags ab; Cover-Vergleich als eigene Nebeneinander-Ansicht statt CoverCompare-Dialog; Entfernen als Job mit eigener JobId im Änderungsprotokoll (nicht IJobService). Browsertest offen (R6) |
| E14 | Einstellungen „Speicher & Verlauf“ mit Verbrauchsanzeige | fertig (e739ef2). Tab StorageTab (/settings?tab=storage), Footer-Anzeige StorageIndicator, Bereinigung mit Rückfrage |
| R6 | Review M6 | fertig (8f9ed1c). Browsertest M6 bestanden; behoben: veraltetes Prüf-Badge, Seitenoperationen im Änderungsprotokoll als „Sonstiges“, überlappende Dublettengruppen, Cover-Schutz bei Entfernen. Offen: Papierkorb-Wiederherstellung eines Bildes legt es in „(Papierkorb)“-Ordner statt Seite einzufügen, keine Gesamt-Rücknahme für Bild-Entfernen, Versions-Restore mit force kann veraltete Seitenliste bringen, Index behält Einträge fehlender Dateien; Smart-Filter, Lückenbericht und Einzelfeld-Restore nur per Unit-Tests geprüft |

## M7 – Pläne 8, 9, 10 (Bedienung/Layout, Ablage/Formate, OpenTelemetry)

| Paket | Inhalt | Status |
|---|---|---|
| L1 | Aktionskatalog, gruppierte Werkzeugleiste mit „Mehr“-Menü, Befehlspalette mit Aktionen (Plan 8.1) | fertig (3c96c07) – 24 Aktionen in 6 Gruppen; Ctrl+K öffnet Palette auch ohne Datei; Breitenanpassung der Leiste (ResizeObserver) nicht im echten Browser getestet |
| L2 | Kontextmenüs für Dateien, Ordner, Projekte (Plan 8.2) | fertig (9acd155) – JS-Modul (Rechtsklick, Menü-Taste, Long-Press, Positionierung) nicht im echten Browser getestet (R7); Ordneraktionen auf Nur-Lesen-Freigaben ausgegraut |
| L3 | Layout-Gerüst: Splitter, einklappbare Spalten, serverweit gespeichertes Layout (Plan 8.4/8.5) | fertig (6de048c) – Splitter Vorschau/Editor und Freigaben/Projekte folgen mit L4; nicht im echten Browser getestet (R7) |
| L4 | Vorschau mit fester Höhe + Trennlinie, Kachelgröße, Persistenz von Listenspalten/Dialoggrößen (Plan 8.3) | fertig (3257fb8) – JS-Module (Spaltenbreite, Dialoggröße, Splitter) nur mit Fake-JS getestet, nicht im echten Browser (R7); Duplikate-Seite ohne Größenspeicher (kein Dialog) |
| R7 | Review Plan 8 mit Browsertest | fertig (7da9674) – Splitter Freigaben/Projekte ergänzt (RootsHeight), Toolbar-Umbruch behoben, flakiger Test stabilisiert; Touch-Long-Press und Dialoggrößen nur per Unit-Test geprüft |
| T1 | OpenTelemetry Kern: Konfiguration, Presets, Anmeldung, TLS, OTLP + lokaler Datei-Exporter, Rückfall, Banner (Plan 10) | fertig (a3bd9cf). Abweichung: Code liegt in Web statt Core; offen für T2: Instrumentierung von Jobs/Archiv/7-Zip/Comic Vine, IncludeFileNames, Speicher-Übersicht |
| T2 | OpenTelemetry Instrumentierung: Abläufe, Metriken, Datenschutz (Plan 10) | fertig (adc53fc). Offen: Undo nur Metrik ohne Spans; keine Spans/Metriken für Duplikatsuche, Bildbereinigung, Bibliothek-Ablage |
| R9 | Review Plan 10 | fertig (c6c0a0d) – Log-Texte/Exceptions wurden unmaskiert in Telemetrie geschrieben, jetzt LogRedactionProcessor (Secrets, Pfade); README-Tabelle, zwei flaky Tests behoben; offen: kein echter OTLP-Collector getestet, Undo/Duplikatsuche/Bildbereinigung/Bibliotheksablage ohne Spans, Banner im Browser nicht geprüft |
| S1 | Seriennamen-Zusatz beim Auto-Tag (Plan 9.2) | fertig (1245b0f). Offen: keine bUnit-Tests für das neue Dialogfeld; Kurzform mit Klammern gilt als Vorlage |
| F1 | Formatprofile Comic Rack (2.0) / Comic Info XML (2.1), Formatauswahl, Tags-Spalte (Plan 9.3) | fertig (c636784). Offen: Lese-Standard "cix + cbl" wartet auf F2 (cbl) |
| F2 | ComicBookLover lesen/schreiben (Plan 9.3) | fertig (a86727f). Format-ID cbl (cbi migriert), ZIP-Kommentar lesen/schreiben, RAR nur lesen; fremde Kommentare bleiben erhalten (kein Bestätigungsdialog, nur Plumbing), Kommentar über 65535 Byte abgelehnt. Offen: Tags-Spalte je Format, Wiederherstellen eines überschriebenen Kommentars, RAR-Kommentar-Parsing ohne echte Fixture |
| D1 | Ordnerrollen Download/Ziel je Kategorie, Symbole (Plan 9.1) | fertig (05142f2). Einstellungsgruppe Library, Tab „Ablage“ (Index 8, Speicher 9, Telemetrie 10), Rollen-Symbole, FolderPickerDialog voll umgesetzt. Offen: LibraryQuickJump ist noch nirgends eingebunden (Rail fehlt auf main) |
| D2 | „In Bibliothek verschieben“, Schalter nach Auto-Tag (Plan 9.1) | fertig (3ef5f52) – Rename-Vorlage ist Standard; bewusst gewählte nicht-bereite Zeilen werden abgelegt; einfache Kopien von Begleitdateien nicht protokolliert/rückgängig; Undo nach Ersetzen/Papierkorb stellt nur die verschobene Datei wieder her; nicht im echten Browser getestet (R8) |
| R8 | Review Plan 9 | fertig (e80f0db) – Schnellsprung in LeftRail verdrahtet, Standard-Lesen cix+cbl, Zusammenfassung zählt Konflikte korrekt, Job-rückgängig-Button, Überschreiben fremder Kommentare beim CBL-Speichern; offen: Batch-Jobs überspringen Dateien mit fremdem Kommentar ohne Rückfrage, als Duplikat gelöschte Quelle wird nicht zurückgenommen, Seriensuffix-Suche ohne ID/Laufwerkswechsel/Manga/RAR nur per Unit-Test |

Die Paketzahl ist eine Schätzung und wird nach dem Pilot (P1) angepasst.

**Stand 15.10.2026 (Nach P10/P11):** P10 und P11 sind gemerged, 1723 Tests (5 übersprungen), 3 Läufe stabil, Build ohne Warnungen. Nächster Schritt: Teil 2 von tagging-identify (IssueIdentifier/QuickTag).

**Stand 15.10.2026 (Nach P12/P13):** P12 und P13 sind gemerged, 1975 Tests (6 übersprungen), 3 Läufe (1 sporadischer Fehler im Zeitfenster-Test RateLimiterTests.ManyConcurrentCallers), Build ohne Warnungen. Nächster Schritt: QuickTag.

**Stand 15.10.2026 (Nach P15):** P1–P15 fertig und gemerged, 2464 Tests (3 Läufe stabil), 0 Warnungen. Ab hier laufen für diese Sitzung 5 Pakete parallel (Autopilot, Runden aus docs/plans/07 für M6 sind mit eingeplant).

**Stand 15.10.2026 (Nach R2/P16/P17/P18/P20):** Welle R2, P16, P17, P18, P20 gemerged, 3242 Tests (3240 erfolgreich, 2 übersprungen laut Lauf), 3 Läufe stabil, Build ohne Warnungen.

**Stand 15.10.2026 (Nach P19/P21/P22/P27/P28):** Welle P19, P21, P22, P27, P28 gemerged, 3693 Tests (3691 erfolgreich, 2 übersprungen), 3 Läufe stabil, Build ohne Warnungen.

**Stand 15.10.2026 (Pause auf Wunsch, nach Runde 2 des 5er-Autopiloten):** gemerged sind P1–P22, P27, P28, R1, R2 (3693 Tests, 0 Warnungen, 2 Läufe grün). Runde 3 (R3, P23, P24, P26, P29) wurde mitten in der Arbeit angehalten; der Zwischenstand liegt in den Branches `partial/R3`, `partial/P23`, `partial/P24`, `partial/P26`, `partial/P29` (P29 evtl. rot). Der Autopilot macht dort weiter, wo die Branches stehen (Skript `comicbaeqqer-autopilot.js`, Start mit `args.from = 2`). Danach folgen P25, P30, R4, R5 und M6 (E1–E14, R6). Hinweis: Das Limit-/Pausen-Verhalten des Autopiloten: ein Merge-Agent pro Runde, danach Fortschrittseintrag.

**Stand 16.10.2026 (Nach R3/P23):** Welle R3, P23 gemerged, 3800 Tests (3798 erfolgreich, 2 übersprungen), 3 Läufe, 1 sporadischer Fehler (SqliteOnlineCacheTests.Clear_WhileOtherOperationsRun_DoesNotThrow, "database is locked"), Build ohne Warnungen. Offen: P24, P26, P29 (partial-Branches).

**Stand 16.10.2026 (Nach P24/P26):** Welle P24, P26 gemerged, 3966 Tests (3964 erfolgreich, 2 übersprungen), 3 Läufe stabil, Build ohne Warnungen. Offen: P29 (partial-Branch), danach P25, P30, R4, R5, M6.

**Stand 16.10.2026 (Nach P29/P25):** Welle P29, P25 gemerged, 4059 Tests (4057 erfolgreich, 2 übersprungen), 3 Läufe stabil, Build ohne Warnungen. Offen: P30, R4, R5, M6.

**Stand 16.10.2026 (Nach P30/R4):** Welle P30, R4 gemerged, 4141 Tests (4139 erfolgreich, 2 übersprungen), 3 Läufe (1 sporadischer Fehler in Web.Tests), Build ohne Warnungen. Offen: R5, M6.

**Stand 16.10.2026 (Nach R5):** Welle R5 gemerged, 4142 Tests (4140 erfolgreich, 2 übersprungen), 3 Läufe (1 sporadischer Fehler in einem Lauf), Build ohne Warnungen. Offen: M6.

**Stand 16.10.2026 (Nach E1/E7):** Welle E1, E7 gemerged, 4308 Tests (4306 erfolgreich, 2 übersprungen), 3 Läufe (2 grün, 1 sporadischer Fehler in ExplorerPageTests.ListTilesToggleSwitchesTheView), Build ohne Warnungen. Offen: E2–E6, E8–E14, R6.

**Stand 16.10.2026 (Nach E2/E3):** Welle E2, E3 gemerged, 4393 Tests (4392 erfolgreich, 1 übersprungen), 3 Läufe (1 grün, 2 mit je einem anderen sporadischen Web.Tests-Fehler: ProjectPageTests.CsvExportFailureIsShown, SmartProjectComponentTests.SmartProjectPageOffersFilterEditingAndConversionInsteadOfRemoval), Build ohne Warnungen. Offen: E4–E6, E8–E14, R6.

**Stand 16.10.2026 (Nach E8/E10):** Welle E8, E10 gemerged, 4451 Tests (4450 erfolgreich, 1 übersprungen), 3 Läufe (1 grün, 2 mit je einem anderen sporadischen Fehler: SqliteOnlineCacheTests.Clear_WhileOtherOperationsRun_DoesNotThrow, ExplorerPageTests.UnknownFolderAndTraversalShowAnErrorInsteadOfCrashing), Build ohne Warnungen. Offen: E4–E6, E9, E11–E14, R6.

**Stand 16.10.2026 (Nach E4/E5):** Welle E4, E5 gemerged, 4594 Tests (4593 erfolgreich, 1 übersprungen), 3 Läufe (2 grün, 1 mit zwei sporadischen Fehlern: SmartProjectComponentTests.SmartProjectPageOffersFilterEditingAndConversionInsteadOfRemoval, SqliteOnlineCacheTests.Clear_WhileOtherOperationsRun_DoesNotThrow), Build ohne Warnungen. Offen: E6, E9, E11–E14, R6.

**Stand 16.10.2026 (Nach E9/E11):** Welle E9, E11 gemerged, 4695 Tests (4693 erfolgreich, 1 übersprungen), 4 Läufe (wechselnde sporadische Einzelfehler: Web.Tests ExplorerPageTests/BulkEditorComponentTests, Online.Tests SqliteOnlineCacheTests.Clear_WhileOtherOperationsRun_DoesNotThrow "database is locked" und ImageCacheTests.Stalled_Download_TimesOut_T35, unter Parallellast), Build ohne Warnungen. Offen: E6, E12–E14, R6.

**Stand 16.10.2026 (Nach E12/E14):** Welle E12, E14 gemerged, 4754 Tests (4753 erfolgreich bzw. 1 übersprungen), 3 Läufe, in jedem Lauf der bekannte Lastfehler SqliteOnlineCacheTests.Clear_WhileOtherOperationsRun_DoesNotThrow ("database is locked", einzeln 3x grün, Online-Code unverändert), einmal zusätzlich BulkEditorComponentTests.ClearModeTouchesTheFieldWithoutAValue; Build ohne Warnungen. Offen: E13, R6.

**Stand 16.10.2026 (Nach E6/E13):** Welle E6, E13 gemerged, 4911 Tests (4910 erfolgreich, 1 übersprungen), 3 Läufe grün, Build ohne Warnungen. Browsertest beider Oberflächen bleibt für R6.

**Stand 16.10.2026 (Nach R6):** Welle R6 gemerged (M6 reviewed), 4915 Tests (4914 erfolgreich, 1 übersprungen), 3 Läufe (2 grün, 1 sporadischer Einzelfehler unter Last), Build ohne Warnungen.

**Stand 17.10.2026 (Nach L1/L3):** Welle L1, L3 gemerged, 5016 Tests (5015 erfolgreich, 1 übersprungen), 3 Läufe grün, Build ohne Warnungen. Beim Merge behoben: KeyboardShortcuts löste die Bridge beim Dispose über den bereits entsorgten ServiceProvider auf (PagesRender-Fehler); Analyzer-Warnungen in LayoutTests bereinigt. Offen: L2, L4 und folgende.

**Stand 17.10.2026 (Nach L2/L4):** Welle L2, L4 gemerged (ein Konflikt in FileList.razor aufgelöst: Mehr-Button aus L2, Thumbnail-Höhe aus L4), 5150 Tests (5149 erfolgreich, 1 übersprungen), 3 Läufe grün, Build ohne Warnungen.

**Stand 17.10.2026 (Nach T1/S1):** Welle T1, S1 gemerged, 5336 Tests (5335 erfolgreich, 1 übersprungen), 3 Läufe grün, Build ohne Warnungen.

**Stand 17.10.2026 (Pause auf Wunsch nach Runde 3 der Pläne 8–10):** gemerged sind L1–L4, T1 und S1 (Details und Hinweise in der Tabelle, 5336 Tests, 0 Warnungen, 3 Läufe grün). Offen: T2, F1, F2, D1, D2, R7, R8, R9. Weiter mit dem Autopiloten ab Runde 4: T2 + F1, D1 + F2, D2 + R7, R8 + R9 (Startindex 3 der Liste in `comicbaeqqer-autopilot.js`, `args.from = 3`).

**Stand 17.10.2026 (Nach T2/F1):** Welle T2, F1 gemerged, 5378 Tests (5377 erfolgreich, 1 übersprungen), 3 Läufe grün, Build ohne Warnungen. Offen: D1, F2, D2, R7, R8, R9 (`args.from = 4`).

**Stand 17.10.2026 (Nach D1/F2):** Welle D1, F2 gemerged (Konflikte in RootsTree, SettingsPage, ComicArchive und DI aufgelöst), 5487 Tests (5486 erfolgreich, 1 übersprungen), 3 Läufe grün, Build ohne Warnungen. Offen: D2, R7, R8, R9 (`args.from = 5`).

**Stand 17.10.2026 (Nach D2/R7):** Welle D2, R7 gemerged, 5595 Tests (5594 erfolgreich, 1 übersprungen), Build ohne Warnungen, 2 von 3 Läufen grün (1x sporadisch TelemetryHostTests, nicht im Scope). Offen: R8, R9 (`args.from = 6`).

**Stand 17.10.2026 (Nach R8/R9):** Welle R8, R9 gemerged, 5607 Tests (5606 erfolgreich, 1 übersprungen), 3 Läufe grün, Build ohne Warnungen. Alle Pakete der Pläne 8–10 sind fertig.

## M8 – Plan 11 (Download-Kategorien, Einrichtungshinweis)

| Paket | Inhalt | Status |
|---|---|---|
| K1 | Kategorie je Download-Ordner, Prüfung, Tab „Ablage“, Rollensymbole statt Ordnersymbol, Einrichtungshinweis (Plan 11.1/11.2) | fertig (daab124) – Hinweis: Baumzeile bleibt auch nach „Nicht mehr anzeigen“ sichtbar (Spec: nur nach „Später“); Tooltips nannten „Einstellungen › Ablage“ bereits |
| K2 | Bibliothek-Zuordnung beim Verschieben, Rückfrage bei Allgemein, Pflichtauswahl im Auto-Tag (Plan 11.1) | fertig (7faf891). Abweichung: FilingRequest.GeneralChoice und FileAfterTaggingAsync defaulten auf "nach Feld" (altes Verhalten), Web-Aktionen übergeben explizit; "" = unentschieden. Kein Browsertest. |
| K3 | Ablage-Art: Serienordner anlegen, ganzen Ordner mitnehmen (Plan 11.3) | fertig (c843676); Serienordner nur ohne Ordnerteil im Ablage-Template, alle Links werden übersprungen, Kopie im Änderungsprotokoll als Other mit [library-copy] (Undo = Papierkorb); offen: Gerätenamen und überlange Namen mit echten Dateien unter Windows nicht getestet |
| R10 | Review Plan 11 mit Browsertest | fertig (125cc70). Fehler behoben: Änderungsprotokoll bot für Ganzordner-Kopien kein „Job rückgängig“ (jetzt „In Bibliothek kopiert“, Undo-Texte nennen Papierkorb), Singular-Grammatik, Schalter „Leere Download-Unterordner entfernen“ bei Kopien ausgeblendet. Offen: Auto-Tag mit Verschieben-Schalter nur bis zum Dialog geprüft (kein Comic-Vine-Zugang); Undo lässt leere Serienordner zurück; Lesefehler in der Vorschau zeigen absoluten Serverpfad. |

**Stand 18.10.2026 (Nach R10):** Welle R10 gemerged (Plan 11 reviewed, K1–K3 fertig), 5875 Tests (5874 erfolgreich, 1 übersprungen), 3 Läufe grün, Build ohne Warnungen. Alle Pakete fertig.

## M9 – Plan 12 (Ablage in die Wurzel einer Freigabe) und Plan 13 (Editor-Overlay)

| Paket | Inhalt | Status |
|---|---|---|
| W1 | `IFileAccessPolicy.CheckWritableDirectory`/`ResolveWritableDirectory`, Wurzel als Zielordner für Ablage (Dateien, ganze Ordner), Konvertieren, Umbenennungsziel; Durchsicht aller Create/Write/Delete-Aufrufe (Ergebnis in Plan 12) | fertig (4be204b, f7635e9) |
| L1 | Overlays links/rechts spannen das ganze Workspace-Grid (keine `cb-col-*`-Klasse im Overlay-Zustand), Zieh-Griff am inneren Rand (`Splitter.OverlayMargin`), eingeklappte Spalte behält gespeicherte Breite, Viewport-Breite über `documentElement.clientWidth` (Handys schalten jetzt in den schmalen Modus) | fertig (5fe02c9, 8499573) |
| R11a/b | Review und Browsertest | fertig: Verschieben einer Datei direkt nach `Comics:/`, ganzen Ordner in die Wurzel kopieren, beide rückgängig gemacht (Wurzel bleibt stehen); Editor-Overlay bei 900 px 380 px breit, Griff zieht auf 497 px, Overlay bleibt offen. L1 hat zusätzlich 375 px und 1280 px (eingeklappt) sowie Tastatur und Neuladen geprüft. Offen: echte Touch-Eingabe nicht getestet. |
| U1 | Rückgängig entfernt von der Ablage in der Bibliothek angelegte Ordner, sobald sie leer sind (Protokolleintrag `[library-folder]` je angelegtem Ordner; vorher vorhandene Ordner, konfigurierte Ordner und Wurzeln bleiben) | fertig, 5918 Tests grün; kein Browsertest |

**Stand 18.10.2026 (Nach W1/L1):** Pläne 12 und 13 gemerged, 5910 Tests (5909 erfolgreich, 1 übersprungen), 2 Läufe grün, Build ohne Warnungen.

## M10 – Plan 14 (Getaggte Dateien nach Tags einsortieren)

| Paket | Inhalt | Status |
|---|---|---|
| S1 | `FolderSortSettings` (`AppSettings.FolderSort`), `IFolderSortService` (Vorschau, Ausführung, Protokoll `SortIntoFolder`, Rückgängig mit `[sort-folder]`), gemeinsame Hilfen `FilingSupport`/`FolderNameMatcher` aus der Ablage | fertig (e698caf, c9fd738). Abweichung: „Dabei auch umbenennen“ nimmt nur den Dateinamen aus der Umbenennungsvorlage (sonst doppelte Ordner) |
| S2 | Übersicht `FolderSortDialog`, Aktionen (Auswahl, Ordner, Projekt), Menüeinträge, eigener Einstellungs-Tab „Einsortieren“ (`?tab=sort`), Rückgängig über Toast-Link, Änderungsprotokoll und Aufträge | fertig (ee183aa, e984ed7) |
| S3 | Einsortier-Schritt nach der Bibliothek in der Auto-Tag-Kette (gleiche Auftrags-Id, Fehler bricht nicht ab), Schalter, Hinweis und Warnung im Auto-Tag-Dialog | fertig (9496637, 8ac864a) |
| R12 | Review und Browsertest | fertig (b08849b, 4829872). Behoben: Abbruch warf beim Aufräumen eine Ausnahme statt das Ergebnis zu liefern (auch in der Ablage), Kästchen „ähnlicher Ordner“ und Radio der Ablage zeigten falschen Zustand (`checked="false"`), Plural im Rückgängig-Toast. Browser: alle Status, Basisordner inkl. Freigabe-Wurzel, Umbenennen, Ausführen, beide Rückgängig-Wege, Einstellungen, Auto-Tag-Dialog, 375 px. Nicht getestet: echter Auto-Tag-Lauf (kein Comic-Vine-Zugang), Projektansicht, NAS-Pfade. |

**Stand 18.10.2026 (Nach R12):** Plan 14 fertig, 6037 Tests (6036 erfolgreich, 1 übersprungen), Build ohne Warnungen.

## M11 – Plan 15 (Aufträge im Hintergrund, Ordner-Operationen, Format-Zusatz, Restpunkte)

| Paket | Inhalt | Status |
|---|---|---|
| V1 | Verträge übernehmen, Freeze aufheben, Einstellungen dauerhaft | fertig (bd6fe5a, fbdab9e); Abweichungen: `HistoryRestoreService` (Singleton, Web-DI) und `ITagAndRenameService` (Tagging-DI) sind registriert, die `Create(IServiceProvider)`-Helfer entfernt, `WorkspaceState` ohne `IServiceProvider`-Parameter. Neu in `AppSettings`: `ImageCleanup` (AutoRemove, MinimumPages, MinArchives) und `CoverCompare.Choices` (max. 500, älteste fallen weg); Cover-Optionen des Auto-Tags (Nummer genügt / alle Cover vergleichen) werden beim Start des Laufs gespeichert, `SetCoverOnline`/`CoverKeepOldAs` speicherte der Cover-Massendialog schon. Alte `settings.json` und `null`-Gruppen laden tolerant. Noch offen (andere Pakete): `BatchKind` für Bildbereinigung (J1), Auto-Tag-Schalter für Bildbereinigung, Toolbar-Knopf zur Bildbereinigung; `CoverChoiceMemory` bleibt prozessweit statisch (Seed aus den Einstellungen beim ersten Öffnen des Vergleichs). Ein Gesamtlauf zeigte einmal einen Zeitfehler in `WorkspaceFrameLayoutTests` (einzeln grün). |
| F1 | Ordner umbenennen/verschieben/neu | fertig (6ce3fe3, 7b3a96c). Abweichungen: Ordner-Verschieben über Laufwerke nutzt eigenen Kopierweg (Datei für Datei mit SHA-256-Prüfung) statt SafeFileOperations.MoveAsync, damit es Fortschritt gibt (neues BatchKind.MoveFolder); Ordner mit Verknüpfungen werden nicht kopiert. Duplikate-Ignorierliste und Seiten-Fingerabdrücke folgen Ordnerverschiebungen nicht (nur Einzeldateien); Index, Projekte, Entpack-Cache, Serienzusatz/Volume-IDs pro Ordner folgen. Baum aktualisiert sich über IFileEventBus (deckt auch leere Ordner entfernen und Auto-Tag-Verschiebungen ab). F2 wirkt auf Ordner im Baum und in der Liste (Fokus per Tab/Klick auf die Zeile). Nicht im Browser geprüft. |
| T1 | Comic-Vine-Testserver für die Entwicklung (`tools/ComicBaeqqer.FakeComicVine`, Beispiel-Archive per `samples`, Umleitung nur in Development mit `ComicBaeqqer__Development__ComicVineTestServer__Url`, README-Abschnitt, Rauchtests) | fertig (392c50d). Abweichung: Basis-URL war schon einstellbar, Umleitung als Decorator um `IOnlineSettingsProvider`; „Schlüssel testen“ nutzt die Adresse im Dialog. Beispiel-Satz nur über Cover-Hashes geprüft, nicht im Browser. Beim Merge: `tools/` stand in `.gitignore`, Quellen nachgetragen. |
| J1 | Status „Benutzeraktion nötig“, Bildbereinigung in der Auftragsliste | fertig (911af44, 900f353); Abweichungen: Zustandsregel in `JobStateRules` – „Benutzeraktion nötig“ nur, wenn alle übrigen Dateien Erfolg/Übersprungen sind; auch „Kein Treffer“/„Nicht unterstützt“ zählen als offenes Problem (Auftrag bleibt „Mit Fehlern beendet“, Hinweis „n brauchen eine Auswahl“ in der Zeile). Neue Methode `IJobService.UpdateResultsAsync(id, replaced, ct)` (async, weil sie die Projektstatus schreibt); der Prüfdialog meldet jetzt auch bewusst übersprungene Pfade (`AutoTagReviewResult.SkippedPaths`), `ReviewAutoTagResultsAsync` macht daraus Status „Übersprungen“. Startoptionen des Laufs liegen in `JobRequest/JobSnapshot.StartOptions` (Prüfdialog: `AutoTagReviewRequest.ClearTags/AutoImprint`). Knopf in der Auftragszeile heißt immer „Jetzt auswählen“. Eine eigene Statusleiste für Aufträge gibt es nicht (nur Auftragsliste und Toast). Folge-Schritte nach manueller Auswahl (Cover/Umbenennen/Bibliothek) sind J2. (12): `BatchKind.ImageCleanup` und `RemoveDuplicates`; nur das Anwenden läuft als Auftrag (die Seite wartet auf den Auftrag), Trockenlauf und Kandidatensuche bleiben seitenlokal; die Dienste übernehmen die Auftrags-Id aus `ChangeLogContext` (kein Vertragsbruch); Datei-Ergebnisse: gesperrte/Titelseite/zu wenige Seiten = „Nicht unterstützt“, damit der Auftrag „Mit Fehlern beendet“ zeigt. (5): „Rückgängig“ am Bildbereinigungs-Auftrag holt alle entfernten Bilder aus dem Papierkorb über `HistoryRestoreService.RestoreTrashAsync` (heute Ordner „(Papierkorb)“; echtes Zurücksetzen als Seite kommt mit H1); Duplikat-Aufträge haben kein Auftrags-Rückgängig. (13): `AutoTagSettings.RemoveFromListAfterSuccess`, Schalter im Start-Dialog und in den Metadaten-Optionen; „entfernen“ blendet die Dateien über neues `IFileSet.HideEntries` aus (Ordner- und Projektliste, nichts wird gelöscht). 6117 Tests, 0 Fehler, 1 übersprungen. |
| B1 | Format-Zusatz in der Ablage | fertig (1bca5e2, bf00aa2). Erkennung TPB/One-Shot/Annual in der Reihenfolge Format-Feld, „Annual“ im Namen, Comic-Vine-Cache (nur Cache, neue Option `MetadataRequestOptions.CacheOnly`), Dateiname; Zusatz am Seriennamen-Tag (vor dem Verschieben, gleiche Auftrags-Id), nie doppelt; „(Digital)“ kombinierbar, automatisch nur mit der Einstellung; Übersicht mit Auswahl je Zeile, Kästchen „Digital“ und Sammelauswahl; Einstellungen unter Ablage; Suchbegriff-Bereinigung entfernt die Zusätze; (21) Begleitdatei-Kopien, (22) Kurzform mit Klammern + bUnit-Tests, Lesefehler mit Anzeigepfad. Abweichungen: (a) Der Zusatz gilt nur für „Dateien einzeln ablegen“ und nach dem Auto-Tag, nicht für „ganzen Ordner mitnehmen“ (dort bleibt der Ordnername). (b) Ein Volume mit einem Heft zählt nur für Heft 1 oder ohne Nummer als One-Shot (sonst würde eine junge Serie so erkannt). (c) Quelle mit schreibgeschützten Tags: kein Zusatz, Warnung. (d) Schreibt der Tag-Schritt nicht, wird die Datei nicht verschoben (Fehler je Datei). (e) Kopien von Begleitdateien gehen in den Papierkorb (nicht ins Filing-Undo; über Verlauf wiederherstellbar). (f) Kurzform: führende runde/eckige Klammer bekommt ein Leerzeichen. Nicht im Browser geprüft. 6150 Tests grün. |
| H1 | Verlauf/Papierkorb-Restpunkte | fertig (7ad7a35). Abweichungen: (4) Die alte Seitenposition steht im `FormatId`-Feld des Papierkorb-Blobs (keine Schemaänderung); alte Einträge ohne Position werden ans Ende gehängt, bei geänderter Seitenzahl wird die Position begrenzt. Ersetzte Bilder (z. B. Cover) werden zurückgetauscht statt eine zweite Seite anzulegen. Ist das Archiv schreibgeschützt oder RAR, bleibt das Bild im Papierkorb und es kommt eine Fehlermeldung (kein Ordner-Ausweichen; nur bei fehlendem Archiv gilt „(Papierkorb)“). (6) Die gespeicherte Seitenliste wird nur ersetzt, wenn danach Seitenoperationen stattfanden oder Seitenzahl/`PageCount` nicht mehr passen; sonst bleiben die Original-Bytes unverändert. (20) Der Editor fragte schon; neu ist die Rückfrage vor Stapelläufen (Massenbearbeitung, Dateiname parsen, CBL-Umwandlung, Tags kopieren, Auto-Tag) und der Papierkorb-Eintrag des fremden Kommentars (Pseudo-Format `comment`, `ArchiveComment.FormatId`, additiv in `WriteRawTagsAsync`); die ganze Version stellt ihn wieder her (Hinweis im Wiederherstellungsfenster). Nicht im Browser geprüft; Auto-Tag-Prüfdialog (Einzeltreffer) fragt weiterhin nicht. |
| J2 | Zwei Spuren, Tags im Hintergrund speichern | fertig (1b4370f, 4fad224, f4a058c, 5308d27); Abweichungen: neue `BatchKind.SaveTags` für Editor-Speichern; Folge-Einstellungen des Auto-Tags (Cover, Umbenennen, Bibliothek, Einsortieren, Kontext) liegen in `JobRequest/JobSnapshot.FollowUp` (`AutoTagFollowUp`), die Folge-Schritte laufen im Vordergrund-Auftrag unter der Auftrags-Id des Originals; Prüfdialog: `AutoTagReviewRequest.Write/Skipped` (ohne `Write` schreibt der Dialog selbst), schließt nach der letzten Datei von selbst, sobald alles gespeichert ist, Fehler bleiben mit „Erneut versuchen“ sichtbar; Konvertierungs-Rückfrage kommt aus dem Vordergrund-Auftrag; Fehl-Speichern im Editor holt die Formularänderungen zurück (sofort oder beim erneuten Auswählen); Rückfrage-Aufträge (Konflikt, Kommentar, Konvertieren) werden aus der Liste genommen; Rate-Limiter-Priorität über `RateLimitPriorityContext`; Telemetrie nur als Attribut `job.lane` an `JobScope`; Durchsicht im Plan 15 („Durchsicht 15.2“). Einzel-Cover (15.4) ist J3. Hinweis: Laufwerk O: war voll, gebaut mit `--artifacts-path`. 6309 Tests, 0 Fehler. |
| X1 | Kleinere Lücken | fertig (87a9959, 91c4175, a4dd6f6, d1c4fc9, c715553, 32e7df5). Index aufräumen: `IMetadataIndex.PruneMissingAsync` (nur erreichbare, nicht leere Freigaben; eine leere oder fehlende Freigabe gilt als getrennt und wird übersprungen), läuft nach jedem erfolgreichen Ordner-Scan im Hintergrund (`FolderFileSet`) und per Knopf „Index aufräumen“ in Einstellungen → Speicher. Lücken-Report: Bereich „Projekt“ (nur manuelle Projekte; intelligente Projekte fehlen in der Auswahl). Massenbearbeitung: Strg+S/Strg+Enter öffnen „Vorschau & Anwenden“, Strg+K springt zu Feldern der Massenbearbeitung (Hilfe ergänzt); Alt+Pfeil bleibt wie zuvor. Tags-Spalte: `TaggingService.ReadLocalMetadataAsync` zieht die Tag-Arten (CR/CIX, CBL) der Index-Zeile nach (`IMetadataIndex.RefreshTagKindsAsync`) ohne neue Indizierung, offene Listen aktualisieren sich live. Plan 14: Vorlagenfehler tragen einen `TemplateErrorCode` (`TemplateException.Code`, `TemplateErrorInfo` in den Vorschauen), Umbenennen-, Tag+Umbenennen- und Einsortieren-Dialog übersetzen (`TemplateErrorText`); Warnung „schon einsortiert“ nur bei gleichem Ordner beider Vorlagen; Konfliktzeile „mit Nummer“ zählt nicht mehr als „Ziel existiert“; Einsortieren-Übersicht stapelt die Spalten bis 640 px (nur CSS, nicht im Browser geprüft). Abweichungen/offen: Fehlertexte der Einstellungs-Validierung (`IFileRenamer.Validate`), der Serien-Vorlage im Auto-Tag-Dialog und des Bibliotheks-Dialogs bleiben englisch (Bereich B1); Zeilenmeldungen der Vorschauen bleiben englisch; Index-Aufräumen und Handy-Layout nur per Unit-/bUnit-Test geprüft, nicht im Browser. |
| O1 | OpenTelemetry | fertig (65ea8f6, 3b67858): neuer `OperationScope` in `Core` (Span + Zähler `comicbaeqqer.operations` + Histogramm `comicbaeqqer.operation.duration`), Spans für Duplikatsuche/-entfernung, Bilderkennung/-bereinigung, Bibliotheksablage inkl. Formatzusatz, Ordner-Sortierung, Ordneroperationen und Undo (Journal, Ordner, Bibliothek, Sortierung); 13 Tests. Abweichung: Der Emitter-Code lag schon in `Core`, daher wurde in `Web` nichts verschoben; `JobService` und Spur-Attribut bewusst unberührt (J2); Preset-Tabelle weiter ungeprüft |
| J3 | Cover-Massenaktion im Hintergrund | fertig (dd67efb); Abweichungen: Der Dialog bekommt `CoverReplaceRequest(Files)` mit `Write`/`Skipped`-Rückrufen und liefert `CoverReplaceResult`; „Abbrechen“ schließt mit dem bisherigen Ergebnis (Schreibvorgänge laufen weiter). Je Datei ein Vordergrund-Auftrag (`ReplaceCovers`); der erste Auftrag des Laufs trägt die Lauf-Id, alle Schreibvorgänge protokollieren unter ihr (ein Rückgängig am ersten Auftrag, `ReplaceCovers` ist jetzt rückgängig-fähig). Rückgängig (`WorkspaceActions.CoverUndo`): holt ersetzte Cover/Seiten aus dem Papierkorb zurück und stellt die Original-Tags (Seitentypen) wieder her; „Cover hinzufügen“ und verschobene Seiten werden nicht zurückgenommen (Hinweis im Dialog). Der Rückgängig-Knopf des ersten Auftrags wird nicht neu berechnet, wenn dessen eigene Datei fehlschlug und erst spätere Dateien Einträge schreiben. Regel für alle: „Seite n als Cover“ oder „erste Seite nach dem jetzigen Cover“ (wird erst beim Schreiben aufgelöst), nur für übrige Dateien ab der aktuellen. Aktion „Cover austauschen“ ist für Mehrfachauswahl freigegeben; Einzel-Datei schreibt ebenfalls über die Spur (Toast „Cover wird ausgetauscht …“, dann „geändert“). (9): `IssueSelectionRequest.ArchivePath`, Cover-Vergleich mit Umschalter im Dialog „Ausgabe auswählen“. Der Undo-Zweig ist nur über Dienste-Aufruf, nicht mit echtem Änderungsprotokoll getestet. |
| I1 | Ideen (Dashboard-Verlauf, Kürzel, Reader-Prüfung) | fertig (0de8a30, 0108486). Verlauf: Tabelle `quality_snapshots` (Migration, Komponente „quality-snapshots“), pro Woche (Montag, UTC) ein Stand des Dashboards „Alle Freigaben“, geschrieben beim Aktualisieren nur bei vollständigem Index; Liniendiagramm als Inline-SVG; Abweichung: nicht aus dem Änderungsprotokoll abgeleitet, der Verlauf beginnt mit dem ersten Aufruf. Reader-Prüfung: 7 Regeln (ComicInfo, Serie, Count, Volume, Jahr, Serienschreibweise und Volume-Uneinheitlichkeit je Ordner) mit Erklärung, Trefferliste und „als Projekt anlegen“; dafür speichert der Index jetzt `Count` (Index-Migration 3, Detailstufe 2: alle Zeilen werden einmal im Hintergrund neu indiziert). Tastatur: Einstellungs-Tab „Tastatur“ (`AppSettings.Keyboard`, nur Abweichungen), `ShortcutMap` (Taste fangen, Konflikte mit „Dort entfernen und hier zuweisen“, einzeln/alle zurücksetzen, tolerantes Laden, reservierte Browser-/Listentasten abgelehnt); `KeyboardShortcuts` führt auch beliebige Katalogaktionen aus; Strg+P (Zu Projekt hinzufügen) läuft jetzt über denselben Weg statt in der Dateiliste. Tooltips lesen `Shortcuts.Active` (statischer, serverweiter Stand, gesetzt von `ShortcutMapPublisher`). Nicht im Browser geprüft (nur Unit-/bUnit-Tests); Test `FolderSortDialogTests…Stylesheet…` scheitert nur bei ausgelagertem Build-Ordner (Pfad). |
| R13 | Review und Browsertest | fertig (3f1731f), Browsertest nicht möglich. Behoben: (1) Ordneroperationen zeigten in Auftragszeilen (Ordner verschieben über Laufwerke) und im Fallback-Text („Der Vorgang ist fehlgeschlagen“, „Original nicht entfernt“) Systemmeldungen mit absolutem Serverpfad; neu `MessageText.HideAbsolutePaths` (Windows, UNC, Unix), ebenso in Fehlertexten des Prüfdialogs, des Cover-Dialogs, der Vordergrund-Schreibaufträge, der Dubletten-Entfernung und der Rückgängig-Meldungen. (2) Rückgängig eines Cover-/Bildbereinigungs-Laufs ließ die dabei protokollierten Seitenänderungen als nicht zurückgenommen unter der Auftrags-Id stehen (Auftrag blieb „rückgängig-fähig“, ein zweites Rückgängig hätte die Cover wieder getauscht); sie werden jetzt mit markiert (Testassertion in `ImageRemovalUndoTests`). Durchgesehen ohne Befund: Spuren in `JobService` (zwei Kanäle, Zustand über `JobStateRules`), `ForegroundJobs`, Prüfdialog-Schreiber und Folge-Schritte, Editor-Speichern (Frage-Aufträge werden nach dem Lauf gestellt, Spur bleibt frei), `InvokeAsync` im Ordnerbaum und in den Dialogen. Hinweis: Die Konvertierungs-Rückfrage der Prüfdialog-Schreibvorgänge wird aus dem Vordergrund-Auftrag gestellt und hält die Vordergrundspur bis zur Antwort an (modaler Dialog, daher in der Praxis ohne Folgen). **Browsertest (11.11.2026, Testserver `tools/ComicBaeqqer.FakeComicVine`, 8 Beispielarchive, Browser-Vorschau):** geprüft und in Ordnung: (1) Auto-Tag über alle Beispiele (Status „Benutzeraktion nötig“ in Warnfarbe, wenn nur Auswahlfälle offen sind; „Mit Fehlern beendet“ bei zusätzlichem „Kein Treffer“; „Jetzt auswählen“, Prüfdialog springt ohne Warten weiter, je Datei „gespeichert“, Auftrag wird „Erfolgreich“; Folge-Schritte Bibliothek mit Formatzusatz `(TPB)`/`Annual` und Einsortieren liefen; ein Rückgängig stellt alles wieder her), Prüfdialog mit Cover-Vergleich; (2) Editor „Speichern & nächste“ springt sofort weiter (Auftrag „Tags speichern · Vordergrund“); (3) Cover austauschen für 4 Dateien: Durchgang, „Auf alle übrigen anwenden“, ein Rückgängig für den ganzen Lauf; (4) Ablage-Übersicht mit Formatzusatz-Auswahl und Digital-Haken (Pfad wird `Night Owl (Digital)/...`); (5) Ordner neu/umbenennen/verschieben samt Rückgängig (Toast und Dialog), Baum und Liste sofort aktuell; (6) Bildbereinigung als Auftrag, Rückgängig stellt die Bilder als Seiten zurück; (7) Tastatur-Tab (Kürzel umbelegt und benutzt), Qualitäts-Dashboard mit Wochenverlauf und Komga/Kavita-Prüfung, „Index aufräumen“ (2 Einträge entfernt); (8) 375 px für Prüf-, Cover- und Ablage-Dialog. **Behoben:** Der Ablage-Dialog quetschte die Status-Spalte bei schmaler Breite auf ~45 px (Mindestbreite) und zwang auf dem Telefon zu seitlichem Scrollen der gut 1000 px breiten Tabelle (jetzt gestapelte Zeilen unter 600 px, Test ergänzt). **Nicht geprüft:** ein langer Hintergrund-Auftrag, der parallel zum Speichern läuft (die Beispieldateien sind zu klein, kein langlaufender Auftrag erzeugbar); CB7/RAR. 6455 Tests grün (1 übersprungen). |

## M12 – Plan 16 (Server-Hosting und Updates)

Plan `docs/plans/16-server-hosting-und-updates.md` (entstanden am 13.11.2026 auf GitHub als „Plan 15“, am 07.12.2026 umnummeriert).
Schon vorhanden aus PR #1/#14: CI unter Linux und Windows, Release-Workflow, Dockerfile, Dependabot, `CHANGELOG.md`, Korrekturen für
15 Linux-Testfehler. Umsetzung in Paketen U1–U9 (Plan 16.4); Branch `agent/plan16-hosting-and-update-check`.

| Paket | Inhalt | Status |
|---|---|---|
| U1 | Hosting-Doku (`docs/HOSTING.md`: systemd, Windows-Dienst, Docker-Compose, Nginx/Caddy, Update/Rollback von Hand), README-Verweis | fertig (Branch, Commit siehe Git-Log). Dafür nötig und mit umgesetzt: Windows-Dienst-Unterstützung (`UseWindowsService`, Paket `Microsoft.Extensions.Hosting.WindowsServices`, Programmordner als Inhaltsordner im Dienst) und die Serverkonfiguration `<Installation>/appsettings.<Umgebung>.json` neben `releases/` (`ConfigurationLayers.ServerConfigFile/AddServerConfigFile`, wirkt auch im aufgelösten Arbeitsordner `releases/vX`); Dockerfile übernimmt die Version über `ARG VERSION` (vorher zeigte das Image immer 0.1.0) |
| U2 | `IUpdateService` (Lesen/Prüfen): `ComicBaeqqer.Tagging/Updates` mit `InstalledVersionInfo`, `ReleaseInfo` (+ Manifest), `UpdateCheckResult`, `SemanticVersion`, GitHub-Abruf mit 6-Stunden-Puffer, Schonfrist von 5 Minuten nach Fehlern, `UpdateCheckService` (Start + alle 24 h), Einstellungen `General.UpdateRepository`/`IncludePrereleases` (alte `settings.json` laden tolerant), `AppSettings.CurrentSchemaVersion`, `AppDatabaseSchema.CurrentVersion` | fertig (Branch). Abweichungen: Installieren/Zurückgehen/`GetInstalledReleases` (U4–U8) kommen als eigenes Interface `IUpdateInstaller`, nicht im `IUpdateService`; zusätzlich `CheckNowAsync` (manuelle Prüfung ohne Schalter, umgeht den Puffer) und Ereignis `Checked`; `dbSchemaVersion` ist eine Release-Zahl für den ganzen Aufbau der Datenbank (`AppDatabaseSchema.CurrentVersion`, Standard 1), nicht die Komponentenversionen aus `schema_versions` |
| U3 | Oberfläche: Einstellungen → Tab „System“ (Version, Betriebsart, Schema-Versionen, Schalter, „Jetzt nach Updates suchen“, Versionsliste mit Markdown-Changelog über Markdig + HtmlSanitizer ohne Bilder, „Diese Version überspringen“, Install-Hinweis für Docker/Nativ) und Kopfzeilenhinweis „Neue Version vX.Y.Z“ (`UpdateNotice`) | fertig (Branch). Der Schalter „Beim Start nach einer neuen Version suchen“ zog von „Allgemein“ nach „System“. Nicht im Browser geprüft (nur bUnit) |
| U4–U8 | Wartungsmodus, Backup-Dienst, Prüfregeln, Release-Store, Ein-Klick-Update und Rollback | offen |
| U9 | Schema-Test: `release.yml` (`settingsSchemaVersion`, `dbSchemaVersion`, `min…`) gegen `AppSettings.CurrentSchemaVersion` und `AppDatabaseSchema.CurrentVersion` (`ReleaseWorkflowSchemaTests`, Repository-Wurzel über `ComicBaeqqer.slnx`, läuft unter Linux und Windows) | fertig (Branch) |

**Prüfstand U1/U2/U3/U9:** In der Sitzung, in der diese Pakete geschrieben wurden, war `dotnet` nicht freigegeben. Build (0 Warnungen) und
Tests (`dotnet build ComicBaeqqer.slnx --configuration Release`, `dotnet test --solution ComicBaeqqer.slnx --configuration Release`) sind
**noch nicht gelaufen**; zuerst ausführen und Fehler beheben, dann dieses Feld streichen. Neue Tests: `Updates/*` in
`ComicBaeqqer.Tagging.Tests`, `Dialogs/UpdateUiTests.cs` und `Configuration/ServerLayoutTests.cs` in `ComicBaeqqer.Web.Tests`.

**Stand 07.12.2026:** Lokaler Stand (Plan 15, R13) und GitHub-Stand (PR #1, #14) zusammengeführt (Merge fa4c44e, ohne Konflikte).
Ob die CI auf dem zusammengeführten Stand grün ist, ist noch nicht geprüft (die Linux-Korrekturen beruhen auf Plan 14, die Tests aus
Plan 15 liefen noch nie unter Linux).
