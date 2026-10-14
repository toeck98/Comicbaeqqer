# Plan 6 – Umbenennung in „ComicBäqqer“

## Ziel

Das Projekt heißt künftig **ComicBäqqer** statt Comicbäcker.

## Schreibweisen

| Verwendung | Neu | Alt |
|---|---|---|
| Anzeigename (UI-Titel, Browser-Tab, Doku, Logs, User-Agent) | `ComicBäqqer` | `Comicbäcker` |
| C#-Namespaces, Projekt- und Assemblynamen, Solution | `ComicBaeqqer` (z. B. `ComicBaeqqer.Core`, `ComicBaeqqer.slnx`) | `Comicbaecker` |
| Konfigurationsabschnitt in `appsettings.json` | `"ComicBaeqqer": { … }` | `"Comicbaecker"` |
| Dateinamen und Bezeichner in Kleinschreibung (Datenbank, Cache, Log-Dateien, Cookies) | `comicbaeqqer` (z. B. `comicbaeqqer.db`) | `comicbaecker` |

Im Code wird `ä` bewusst zu `ae`. Umlaute sind in C#-Bezeichnern zwar erlaubt, machen aber
Probleme bei NuGet-Paket-IDs, Docker-Image-Namen, Dienstnamen unter Linux (systemd), manchen
Build-Tools und auf Konsolen ohne UTF-8. In allem, was der Benutzer sieht, steht `ComicBäqqer`.

## Zeitpunkt

**Direkt nach Fertigstellung des Grundgerüsts und vor der parallelen Umsetzung der Module.** In
diesem Moment enthält das Repository nur Gerüst-Code, der Umbau ist also rein mechanisch. Die
Worktrees der Umsetzungs-Agenten zweigen danach schon vom umbenannten Stand ab. Später, mit 10
parallelen Zweigen, wäre der Aufwand und das Konfliktrisiko deutlich größer.

## Ablauf

1. Warten, bis der laufende Gerüst-Workflow (Fertigstellung + Review) abgeschlossen und committet ist.
2. Projektordner und Dateien per `git mv` umbenennen: `src/Comicbaecker.*` → `src/ComicBaeqqer.*`,
   `tests/Comicbaecker.*` → `tests/ComicBaeqqer.*`, `Comicbaecker.slnx` → `ComicBaeqqer.slnx`.
   `git mv` erhält die Historie.
3. Textersetzung in allen Quelltexten, Projektdateien, Konfigurationen und Dokumenten:
   `Comicbaecker` → `ComicBaeqqer`, `comicbaecker` → `comicbaeqqer`, `Comicbäcker` → `ComicBäqqer`.
   **Ausnahme** sind Verweise auf den Pfad des Repository-Ordners (`O:\source\Comicbäcker`), siehe unten.
4. `dotnet build` (0 Warnungen), `dotnet test`, Web-App starten und den Titel „ComicBäqqer“ prüfen.
5. Mit „Rename project to ComicBäqqer“ committen.
6. Die Umsetzungspläne (`docs/IMPLEMENTATION-PLAN.md`) und das Gedächtnis des Assistenten auf den
   neuen Namen umstellen.

## Repository-Ordner

Der Ordner `O:\source\Comicbäcker` bleibt vorerst so, weil die laufende Sitzung darin arbeitet.
Du kannst ihn jederzeit selbst umbenennen, z. B. in `O:\source\ComicBäqqer`, idealerweise zwischen
zwei Sitzungen. Git und das Projekt funktionieren danach unverändert, denn alle Pfade im Projekt
sind relativ.

## Bereits bestehende Daten

Da noch nichts produktiv läuft, gibt es keine bestehenden Datenbanken oder Konfigurationen zu
migrieren. Eine Übergangslösung für den alten Konfigurationsabschnitt `Comicbaecker` ist nicht nötig.
