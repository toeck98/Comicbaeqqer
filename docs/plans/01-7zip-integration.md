# Plan 1 – 7-Zip-Konsolenversion für RAR/CBR, 7z/CB7 (und TAR/CBT)

## Ziel

Alle Archivformate außer ZIP/CBZ werden über die **7-Zip-Konsolenversion** verarbeitet, die der
Administrator auf dem Server installiert und in der Konfiguration einträgt. Es gibt dafür nur
**einen** Backend-Pfad. SharpCompress entfällt, damit nicht zwei Implementierungen gepflegt und
getestet werden müssen.

| Format | Lesen | Tags schreiben/löschen | Bemerkung |
|---|---|---|---|
| ZIP / CBZ | intern (`System.IO.Compression`) | intern, atomar | schnell, in-process, kein 7-Zip nötig |
| 7z / CB7 | 7-Zip | **7-Zip** (`7z a` / `7z d` auf Temp-Kopie, atomar ersetzt) | volle Unterstützung |
| TAR / CBT | 7-Zip | 7-Zip | kostet fast nichts zusätzlich |
| RAR / CBR (RAR4 + RAR5) | 7-Zip | **nicht möglich** | 7-Zip kann RAR nicht erzeugen (proprietäres Format) |

**Schreiben in CBR:** Beim Speichern von Tags in eine CBR-Datei fragt ComicBäqqer nach und
konvertiert die Datei in ein beschreibbares Format. Standard ist **CBZ**, CB7 ist in den
Einstellungen wählbar. Das Original wird erst ersetzt bzw. gelöscht, wenn die neue Datei
verifiziert wurde, und auch das nur, wenn die Einstellung „Original nach Konvertierung löschen“
aktiv ist. Danach zeigen Explorer und Projekte automatisch auf die neue Datei.

Ist 7-Zip nicht konfiguriert oder nicht auffindbar, erscheinen CBR/CB7/CBT-Dateien weiterhin im
Explorer. Sie werden dann als „nicht unterstützt – 7-Zip nicht konfiguriert“ markiert, statt
eines unklaren „kein Comic-Archiv“ (vgl. GitHub #701).

## Konfiguration (Admin, `appsettings.json`)

```jsonc
"ComicBaeqqer": {
  "Tools": {
    "SevenZip": {
      // Windows: "C:\\Program Files\\7-Zip\\7z.exe"; Linux: "/usr/bin/7zz" (offizielles 7-Zip) oder "/usr/bin/7z" (p7zip)
      "Path": "C:\\Program Files\\7-Zip\\7z.exe",
      "TimeoutSeconds": 120,          // pro Aufruf; Abbruch durch Benutzer jederzeit
      "MaxParallelProcesses": 4,      // serverweit begrenzt (SemaphoreSlim)
      "ExtractCacheDirectory": "",    // leer = <DataDirectory>/cache/extract
      "ExtractCacheMaxMB": 2048       // LRU, älteste Einträge werden gelöscht
    }
  }
}
```

Benutzereinstellung (Einstellungsseite): **Zielformat bei Konvertierung von CBR** = CBZ (Standard) | CB7;
„Original nach erfolgreicher Konvertierung löschen“ (Standard: aus).

Beim Start prüft der Server mit `7z i` bzw. dem Kopfzeilen-Output, ob 7-Zip vorhanden ist, liest die
Version und protokolliert sie. Die Einstellungsseite zeigt Pfad, Version und Status (grün/rot) und
bietet eine Schaltfläche „Erneut prüfen“.

## Technische Umsetzung

### `ISevenZipRunner` (Core, `Archives/SevenZip/`)

* Startet den Prozess **ohne Shell** mit `ProcessStartInfo.ArgumentList` (kein String-Zusammenbau,
  keine Probleme mit Apostrophen oder Klammern in Dateinamen, vgl. #60, #449).
* Standardschalter bei jedem Aufruf: `-y` (keine Rückfragen), `-bd` (keine Fortschrittsanzeige),
  `-sccUTF-8` (Konsolenausgabe in UTF-8, wichtig für Umlaute in Dateinamen) und `-p<Dummy>`, damit
  verschlüsselte Archive nie interaktiv nach einem Passwort fragen. Stdin wird sofort geschlossen.
* Timeout und `CancellationToken`: Bei Abbruch wird der Prozessbaum beendet (`Kill(entireProcessTree: true)`).
* Exit-Codes werden auf eigene Fehlerarten abgebildet: 0 = OK, 1 = Warnung (protokollieren, Ergebnis prüfen),
  2 = schwerer Fehler (beschädigt, Passwort, …), 7 = Kommandozeilenfehler (Bug bei uns), 8 = Speicher,
  255 = abgebrochen. Stderr wird ausgewertet, um „Wrong password“, „Can not open the file as archive“
  und „Data error“ zu unterscheiden. Die Fehlermeldung nennt immer die Datei (KI-REQ-11).
* Ein serverweites Semaphor begrenzt die Zahl paralleler 7-Zip-Prozesse.

### Befehle

| Zweck | Aufruf |
|---|---|
| Inhalt auflisten | `7z l -slt -ba <archiv>`. Der Parser liest die `Path = … / Size = … / Attributes = … / Encrypted = …`-Blöcke und funktioniert auch ohne `-ba`. |
| Format erkennen | aus der `Type = …`-Zeile von `l -slt`; zusätzlich prüfen wir selbst die Magic Bytes (KI-REQ-10) |
| Eine Datei lesen (ComicInfo.xml, Cover) | `7z e -so <archiv> -- <eintrag>` (Daten auf stdout) |
| Seiten anzeigen / blättern | einmal komplett entpacken: `7z x <archiv> -o<cacheDir> -y`, danach aus dem Cache lesen (siehe unten) |
| ComicInfo.xml schreiben (7z/tar) | Temp-Kopie im selben Ordner → `7z d <kopie> ComicInfo.xml` → `7z a <kopie> <tmpdir>/ComicInfo.xml` → verifizieren → atomar ersetzen |
| Tags löschen (7z/tar) | Temp-Kopie → `7z d` → verifizieren → ersetzen |
| Konvertieren nach CBZ | entpacken in ein Temp-Verzeichnis → intern als ZIP schreiben (natürliche Sortierung, ComicInfo.xml) → verifizieren |
| Konvertieren nach CB7 | entpacken → `7z a -t7z <ziel.tmp> <dateien>` → verifizieren → umbenennen |

### Entpack-Cache (Performance)

Bei RAR- und solid-7z-Archiven muss 7-Zip für jede einzelne Datei alles davor Liegende mit
entpacken. Wer einzeln Seite für Seite liest, entpackt deshalb immer wieder dasselbe.

* Beim ersten Öffnen der Seitenansicht wird das Archiv einmal vollständig in
  `<ExtractCache>/<hash(pfad+größe+mtime)>/` entpackt. Danach werden alle Seiten, Thumbnails und
  Bild-Hashes für die Identifikation direkt von dort gelesen.
* Ändert sich das Archiv (Größe oder mtime), wird der Eintrag ungültig. Der Cache ist nach LRU
  begrenzt (`ExtractCacheMaxMB`) und wird beim Start aufgeräumt.
* Nur für ComicInfo.xml und das Cover (z. B. für Explorer-Spalten und Thumbnails) wird gezielt
  `e -so` verwendet, ohne alles zu entpacken.

### Sicherheit

* **Zip-Slip:** Nach jedem Entpacken prüfen wir, dass jede entpackte Datei innerhalb des
  Zielverzeichnisses liegt. Einträge mit absoluten Pfaden oder `..` lösen den Fehler „verdächtiges Archiv“ aus (SRC-10).
* Alle Archivpfade und Zielpfade laufen durch `IFileAccessPolicy`. Temp-Kopien liegen im selben
  Ordner wie das Original, also innerhalb der freigegebenen Roots, damit das Ersetzen atomar bleibt.
  Der Entpack-Cache liegt im DataDirectory.
* Verschlüsselte Archive erkennen wir (`Encrypted = +`) und markieren sie als „passwortgeschützt – nicht unterstützt“.
* Die Größe beim Entpacken wird begrenzt (Summe der `Size`-Werte aus der Auflistung gegen ein Limit),
  damit eine „Zip-Bombe“ den Server nicht füllt.

### Auswirkungen auf das Grundgerüst

* `Directory.Packages.props`: SharpCompress entfernen.
* Neu: `SevenZipOptions` (gebunden an `ComicBaeqqer:Tools:SevenZip`), `ISevenZipRunner`,
  `SevenZipArchiver` (implementiert dieselbe Archiver-Abstraktion wie ZIP und Ordner) sowie
  `IExtractCache`.
* `ArchiveCapabilities { CanRead, CanWriteTags, NeedsConversionToWrite, UnsupportedReason }` pro Datei.
  UI und Batch-Jobs entscheiden ausschließlich darüber.
* Neue Benutzereinstellungen: `ConversionTargetFormat` (Cbz|Cb7), `DeleteOriginalAfterConversion`.
* Neuer Status in `OperationStatus`: `Unsupported` (z. B. 7-Zip fehlt oder Archiv verschlüsselt).
* `RarToolMissing` bzw. die `rar`-Einstellungen des Originals entfallen.

## Tests

* Unit-Tests für den `-slt`-Parser mit echten Ausgaben (Windows-7z, `7zz` unter Linux, Dateinamen
  mit Umlauten/Leerzeichen/Klammern, verschlüsselte Archive, RAR5) als Fixtures. Diese Tests
  brauchen kein installiertes 7-Zip.
* Integrationstests mit echtem 7-Zip (werden übersprungen, wenn 7-Zip fehlt):
  - CB7 erzeugen, Tags schreiben, lesen, löschen; Prüfung, dass nach jedem Schritt alle Seiten
    unverändert sind (Byte-Vergleich).
  - CBR → CBZ und CBR → CB7 konvertieren und dabei Seitenreihenfolge und Inhalt vergleichen.
  - Abbruch während des Entpackens: kein Rest-Temp, Original unverändert.
  - Zip-Slip-Archiv (Eintrag `../../x`) wird abgewiesen.
* Für die Tests liegt eine kleine CBR-Testdatei im Testprojekt. Sie lässt sich nicht mit 7-Zip
  erzeugen, deshalb wird sie einmalig mit WinRAR erstellt oder einem Open-Source-Projekt mit
  passender Lizenz entnommen.

## Welche 7-Zip-Variante? (Ergänzung 15.10.2026)

Nicht jede 7-Zip-Konsolenversion kann alle Formate lesen:

| Programm | 7z/CB7 | ZIP, TAR | RAR/CBR |
|---|---|---|---|
| `7z.exe` + `7z.dll` (aus der Installation, Windows) | ja | ja | **ja** |
| `7zz` (offizielles 7-Zip für Linux, auch Windows-Konsolenversion ab 7-Zip 21) | ja | ja | **ja** |
| `p7zip` / `7z` unter Linux | ja | ja | ja (mit RAR-Plugin) |
| `7za.exe` (7-Zip Extra) | ja | ja | **nein** |
| `7zr.exe` (reduzierte Version) | ja | **nein** | **nein** |

Für **CBR** braucht man also `7z.exe` (zusammen mit `7z.dll` im selben Ordner) bzw. `7zz`. Mit nur
`7zr.exe` funktionieren **CB7**-Dateien, CBR-Dateien nicht.

Deshalb stellt ComicBäqqer beim Start über `7z i` fest, **welche Formate die konfigurierte Variante
wirklich beherrscht**, und zeigt das in den Einstellungen an (z. B. „7-Zip 24.08 – kann: 7z, ZIP, TAR – kann
nicht: RAR“). Dateien eines nicht unterstützten Formats werden als „nicht unterstützt – dieses 7-Zip
kann kein RAR“ markiert (Status `Unsupported`), statt mit einem unklaren Fehler zu scheitern.

**Ablageort für die Entwicklung:** `tools/7zip/` im Repository-Ordner (steht in `.gitignore`, die Binärdateien
kommen nicht ins Repository). Dort liegen `7z.exe` und `7z.dll` bzw. `7zz`. Die Integrationstests
suchen das Programm in dieser Reihenfolge: Umgebungsvariable `COMICBAEQQER_TEST_7Z`, dann
`tools/7zip/` (vom Ausgabeordner der Tests aus aufwärts gesucht, damit es auch aus Worktrees gefunden
wird), dann die üblichen Installationspfade. Fehlt das Programm, werden die Tests übersprungen. Für den
Betrieb trägt der Admin den Pfad wie gehabt in `ComicBaeqqer:Tools:SevenZip:Path` ein.

## Entscheidungen (14.10.2026)

1. Zielformat bei der Konvertierung von CBR ist **CBZ**. CB7 bleibt als Einstellung wählbar.
2. Der Server soll unter **Windows und Linux** laufen. Beide Varianten werden getestet und dokumentiert:
   - Windows: `7z.exe` (7-Zip ab Version 19).
   - Linux: das offizielle `7zz` (7-Zip ab Version 21) oder `p7zip`. Die Erkennung beim Start
     akzeptiert beide und protokolliert, welche Variante gefunden wurde.
   - Die Integrationstests laufen auf beiden Plattformen, z. B. unter Windows nativ und unter
     Linux in einem Container.
