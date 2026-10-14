# Plan 5 – Auto-Tag mit vorgegebener Comic-Vine-Volume-ID

## Ziel

Beim Auto-Tag soll man die **Comic-Vine-ID eines Volumes** angeben können. Ein Volume ist bei
Comic Vine eine Serie, z. B. *X-Men (1991)* mit der ID `4050-4605`. ComicBäqqer sucht dann
**nur in diesem Volume** nach den passenden Heften, statt über die Seriensuche viele ähnlich
benannte Serien durchzuprobieren.

Vorteile:

* Treffsicherheit. Es gibt keine Verwechslung zwischen *X-Men (1963)*, *X-Men (1991)*,
  *X-Men (2010)*, *X-Men Annual*, … Genau diese Verwechslungen sind die häufigste Ursache falscher
  Treffer beim Auto-Tag (vgl. GH #448, #638, #9, #456).
* Schnelligkeit und Schonung des API-Limits. Statt Seriensuche plus Cover-Vergleich über viele
  Kandidaten braucht es **einen** Abruf der Heftliste des Volumes (100 Hefte pro Anfrage, danach
  aus dem Cache). Das zählt bei 100 Anfragen pro Stunde (GH #692).

Der Wunsch steht schon in der Feature-Liste des Originals („Specify CV Series ID for auto-tag“,
GC #31, `todo.txt`), wurde dort aber nie umgesetzt.

## Bedienung

### Auto-Tag-Dialog

Neuer Abschnitt **„Suchbereich“**:

* ( ) **Automatisch** (wie bisher: Seriensuche über Serienname/Jahr/Verlag)
* ( ) **Nur in bestimmtem Volume / bestimmten Volumes**
  * Eingabefeld: akzeptiert jede der folgenden Schreibweisen:
    - `4605`
    - `4050-4605`
    - die komplette Comic-Vine-URL `https://comicvine.gamespot.com/x-men/4050-4605/`
  * Mehrere Volumes sind möglich, getrennt durch Komma, Zeilenumbruch oder jeweils als URL, z. B.
    die Hauptserie plus die zugehörigen Annuals.
  * **Sofortige Bestätigung:** Nach der Eingabe lädt ComicBäqqer die Volume-Daten und zeigt sie
    als Karte an: Cover, Name, Startjahr, Verlag, Anzahl der Hefte. So fällt ein Tippfehler in der
    ID sofort auf. Eine ungültige ID wird rot markiert („Volume 4050-46050 nicht gefunden“).
  * Schaltfläche **„Volume suchen …“** öffnet die normale Seriensuche, um die ID bequem
    auszuwählen statt sie abzutippen.
* ( ) **Volume aus vorhandenen Tags verwenden.** Haben die Dateien schon einmal Comic-Vine-Daten
  bekommen, steht die Volume-ID bereits in den Tags (Notes `[CVDB…]` bzw. Web-Link). Dann wird je
  Datei deren eigenes Volume verwendet; Dateien ohne ID fallen auf „Automatisch“ zurück. Das ist
  ideal zum Auffrischen bereits getaggter Bestände (vgl. GH #233, #612).
* ☐ **Für diesen Ordner merken** (nur im Explorer) bzw. **für dieses Projekt merken.** Beim
  nächsten Auto-Tag in diesem Ordner oder Projekt ist das Volume dann vorausgewählt.

### Zuordnung der Hefte innerhalb des Volumes

Für jede Datei:

1. **Heftnummer bestimmen**, in der Reihenfolge vorhandene Tags, dann Dateiname-Parser. Die
   Optionen des Dialogs gelten weiter, z. B. „Heft 1 annehmen, wenn keine Nummer“.
2. **In der Heftliste des Volumes nachschlagen**, mit normalisiertem Nummernvergleich über
   `IssueString`: `1` = `001` = `1.0`, `½` = `0.5`, Suffixe wie `1.MU` oder `5AU` werden
   berücksichtigt.
   - **Genau ein Treffer → Cover-Kontrolle:** Das Cover der Datei wird mit dem Comic-Vine-Cover
     des Heftes verglichen (inklusive alternativer Cover). Passt es, ist das Ergebnis `Success`.
     Passt es nicht, wird das Ergebnis `LowConfidence` und landet im Prüfdialog. So fallen z. B.
     falsche Nummern im Dateinamen auf. Die Cover-Kontrolle lässt sich im Dialog abschalten
     („Nummer genügt“).
   - **Mehrere Treffer** (dieselbe Nummer mehrfach im Volume, z. B. zwei #0, GH #448): Das Cover
     entscheidet, wenn es eindeutig ist; sonst `MultipleMatches` → Prüfdialog.
   - **Kein Treffer:** Die Heftliste wird **einmal frisch** von Comic Vine geladen, denn die
     Cache-Daten können veraltet sein, wenn neue Hefte erschienen sind (GH #846). Bleibt es ohne
     Treffer, ist das Ergebnis `NoMatch` mit klarer Meldung: „Heft #13 nicht in *X-Men (1991)*
     (4050-4605, 280 Hefte)“.
3. **Keine Heftnummer ermittelbar:** optionaler Schalter „**Cover mit allen Heften des Volumes
   vergleichen**“. Das ist langsamer und braucht ein Bild pro Heft; für große Volumes wird vorher
   die geschätzte Dauer angezeigt. Ist der Schalter aus, wird das Ergebnis `NoMatch` mit dem Hinweis
   „keine Heftnummer“.
4. **Mehrere Volumes angegeben:** Gesucht wird in allen angegebenen Volumes. Die Comic-Vine-API
   erlaubt `filter=volume:id1|id2,issue_number:n`, also eine einzige Anfrage. Gibt es Treffer in
   mehreren Volumes, entscheidet das Cover, sonst gilt `MultipleMatches`.

Das Übernehmen der Daten (Merge-Reihenfolge, „vorhandene Tags löschen“, Notiz „Tagged with …“)
läuft danach exakt wie beim normalen Auto-Tag über den einen `TaggingService` (KI-REQ-01).

### Auch in der manuellen Online-Suche (eine Datei)

Im Dialog „Online suchen“ gibt es zusätzlich das Feld **„Volume-ID / URL“**. Es überspringt die
Seriensuche und öffnet direkt die Heftauswahl dieses Volumes, mit vorausgewählter Nummer. Das
Feld akzeptiert ebenso eine **Issue-ID/URL** (`4000-…`). Dann wird genau dieses Heft geladen und
zur Übernahme angezeigt.

### In Projekten mit mehreren Serien

Ein Projekt kann Dateien mehrerer Serien enthalten. Dafür gibt es im Auto-Tag-Dialog die
Möglichkeit, **pro Ordner** ein Volume zuzuordnen: Eine Tabelle listet die Ordner der Auswahl mit
der jeweils gemerkten Volume-ID, die sich dort ändern lässt. Dateien in Ordnern ohne Zuordnung
laufen auf „Automatisch“.

## Technische Umsetzung

* **Parser für IDs/URLs (Core):** `ComicVineIdParser.TryParse(text)` → `(Kind: Volume|Issue, Id)`.
  Er akzeptiert `n`, `4050-n`, `4000-n` und URLs der Form `…/4050-n/` bzw. `…/4000-n/`, auch mit
  Query oder Fragment. Jedes andere Format wird abgelehnt.
* **Online (vorhandene Verträge):** `IMetadataSource.FetchSeriesAsync(id)` liefert die
  Bestätigungskarte, `FetchIssuesInSeriesAsync(id, forceRefresh)` die Heftliste (mit
  Cache-Umgehung für den „einmal frisch laden“-Fall). Für mehrere Volumes kommt
  `FetchIssuesBySeriesAndNumberAsync(ids[], number, year?)` hinzu. Alles ist null-sicher, siehe
  T26 und SRC-23.
* **Identifikation (Tagging):** `IdentificationOptions` erhält `Scope` (Auto | FixedVolumes |
  FromExistingTags), `VolumeIds`, `RequireCoverConfirmation` (Standard: an) und
  `CompareAllCoversWhenNoNumber` (Standard: aus). `IssueIdentifier` bekommt dafür einen eigenen
  Pfad `IdentifyInVolumesAsync`, der die Seriensuche überspringt, aber dieselbe Cover-Bewertung,
  dieselben Schwellwerte und dieselben Ergebnis-Status (KI-REQ-04) wie der normale Pfad verwendet.
* **Gemerkte Zuordnungen:** Tabelle `volume_assignments(scope_type: Folder|Project, scope_key,
  volume_ids, updated_utc)` in `comicbaeqqer.db`. Ordner werden als Freigabename + relativer Pfad
  gespeichert, wie bei den Projekten.
* **Volume-ID aus Tags:** Der Reader holt die Series-ID aus Notes und Web. Der Metadaten-Index aus
  Plan 2 speichert sie ohnehin; Plan 3 braucht sie auch für den CBL-Import.

## Tests

* ID-Parser: alle Schreibweisen, ungültige Eingaben, URLs mit Query/Fragment.
* Identifier mit aufgezeichneten Comic-Vine-Antworten:
  - eindeutige Nummer + passendes Cover → `Success`
  - unpassendes Cover → `LowConfidence`
  - doppelte Nummer → `MultipleMatches`
  - Nummer fehlt im Cache, ist aber nach dem Neuladen da → `Success`, mit genau einem Neuladen
  - Nummer existiert nicht → `NoMatch` mit Meldung
  - mehrere Volumes → genau eine API-Anfrage
  - Nummernnormalisierung: `001`, `1.0`, `½`, `1.MU`
* Bestätigungskarte: ungültige ID, Netzwerkfehler, Rate-Limit (wartet sichtbar, kein „nicht gefunden“).
* Gemerkte Zuordnungen pro Ordner/Projekt: Speichern, Vorbelegen, Überschreiben.
