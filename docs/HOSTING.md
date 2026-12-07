# ComicBäqqer als Server betreiben

Diese Anleitung beschreibt, wie ComicBäqqer dauerhaft auf einem Server läuft: **nativ unter Linux** (systemd), **nativ unter Windows**
(Windows-Dienst) oder **in Docker**. Sie gehört zu Plan 16 (`docs/plans/16-server-hosting-und-updates.md`, Abschnitt 16.1). Die
Release-Archive und das Docker-Image erzeugt der GitHub-Workflow `release.yml` bei jedem Tag `vX.Y.Z`.

Alle drei Betriebsarten folgen derselben Regel: **Programm und Daten sind getrennt.** Das Programm (ein Release-Ordner) lässt sich
austauschen, ohne dass Einstellungen, Datenbank oder Konfiguration berührt werden.

| | Programm | Konfiguration | Daten |
|---|---|---|---|
| Linux | `/opt/comicbaeqqer/releases/vX.Y.Z`, Verweis `current` | `/opt/comicbaeqqer/appsettings.Production.json` | `/opt/comicbaeqqer/data` |
| Windows | `C:\ComicBaeqqer\releases\vX.Y.Z`, Junction `current` | `C:\ComicBaeqqer\appsettings.Production.json` | `C:\ComicBaeqqer\data` |
| Docker | Image `ghcr.io/toeck98/comicbaeqqer:X.Y.Z` | Umgebungsvariablen (`ComicBaeqqer__…`) | Volume `/data` |

## Inhalt

1. [Vorab: Sicherheit und Konfiguration](#vorab-sicherheit-und-konfiguration)
2. [Linux (systemd)](#linux-systemd)
3. [Windows (Dienst)](#windows-dienst)
4. [Docker und docker-compose](#docker-und-docker-compose)
5. [Reverse Proxy (Nginx, Caddy)](#reverse-proxy-nginx-caddy)
6. [Updates und Rollback](#updates-und-rollback)
7. [Fehlersuche](#fehlersuche)

## Vorab: Sicherheit und Konfiguration

* **Ohne Anmeldung kann jeder, der den Port erreicht, alle Freigaben bearbeiten.** Standard ist `Security.Authentication = "None"`.
  Lass die Anwendung deshalb nur auf `127.0.0.1` lauschen und schütze den Zugang im Reverse Proxy (TLS, Benutzer/Passwort oder
  Single Sign-on) oder durch das Netzwerk. Die Windows-Anmeldung (`"Windows"`, Negotiate) funktioniert in der Regel nur, wenn die
  Browser direkt mit der Anwendung sprechen, nicht hinter einem Reverse Proxy.
* **Der Datenordner muss ein absoluter Pfad sein** (`ComicBaeqqer:DataDirectory`). Ein relativer Wert wie das Standardwort `data` gilt
  relativ zum Programmordner, läge also in `releases/vX.Y.Z` und ginge beim nächsten Versionswechsel „verloren“ (er bliebe in der
  alten Version liegen).
* **Die Release-Archive enthalten nur `appsettings.example.json`, nie `appsettings.json`.** Ein Update überschreibt deshalb nie deine
  Konfiguration. Die Vorlage zeigt alle Schlüssel mit Erklärungen.
* Die Reihenfolge der Konfiguration (spätere gewinnen): `appsettings.json` im Programmordner → `appsettings.<Umgebung>.json` im
  Programmordner → **`appsettings.<Umgebung>.json` im Installationsordner** (neben `releases/`, siehe unten) → Umgebungsvariablen
  (`ComicBaeqqer__…`) → Kommandozeile. Auf einem Server ist die Umgebung `Production` (Standard, wenn `ASPNETCORE_ENVIRONMENT` fehlt).
* Läuft das Programm aus `<Installation>/current` oder `<Installation>/releases/vX.Y.Z`, lädt es **automatisch** die Datei
  `<Installation>/appsettings.Production.json`. Im Start-Log steht „Server installation detected“; oben auf der Einstellungsseite
  (Bereich „Konfigurationsdateien“) steht, welche Dateien geladen wurden. Änderungen der Datei gelten nach einem Neustart des Dienstes.
* Geheimnisse (Telemetrie-Token, Comic-Vine-Schlüssel steht in den Einstellungen im Datenordner) gehören nicht in Dateien, die in
  Git landen, sondern in die Umgebungsvariablen des Dienstes bzw. in eine Datei mit eingeschränkten Rechten.

Eine **Beispielkonfiguration** für einen Server (`appsettings.Production.json`, Linux; unter Windows andere Pfade):

```json
{
  "ComicBaeqqer": {
    "DataDirectory": "/opt/comicbaeqqer/data",
    "FileAccess": {
      "Roots": [
        { "Name": "Comics", "Path": "/srv/comics", "ReadOnly": false },
        { "Name": "Archiv", "Path": "/srv/archiv", "ReadOnly": true }
      ]
    },
    "Tools": { "SevenZip": { "Path": "/usr/bin/7zz" } },
    "Security": { "Authentication": "None" }
  }
}
```

Dieselben Werte lassen sich als Umgebungsvariablen setzen, z. B. `ComicBaeqqer__DataDirectory=/opt/comicbaeqqer/data` oder
`ComicBaeqqer__FileAccess__Roots__0__Path=/srv/comics` (ein Doppelunterstrich ersetzt den Doppelpunkt, Listen werden nummeriert).

## Linux (systemd)

### Voraussetzungen

* 64-Bit-Linux (x64) mit systemd.
* **ASP.NET Core Runtime 10** (`aspnetcore-runtime-10.0` der Distribution bzw. von dotnet.microsoft.com). Das SDK ist nicht nötig.
* `libfontconfig1` (Bildverarbeitung) und optional **7-Zip** für RAR/CB7/CBT, z. B. unter Debian/Ubuntu:
  `sudo apt install libfontconfig1 7zip` (das Programm heißt dann `/usr/bin/7zz`).

### Verzeichnislayout

```
/opt/comicbaeqqer/
├── releases/
│   ├── v0.1.0/                      entpacktes Release-Archiv
│   └── v0.2.0/
├── current  ->  releases/v0.2.0     Symlink auf die aktive Version
├── appsettings.Production.json      Konfiguration des Servers (bleibt bei Updates)
└── data/                            Datenordner: settings.json, comicbaeqqer.db, Verlauf, Papierkorb, Protokolle, Sicherungen
```

### Einrichten

```bash
# Benutzer und Ordner
sudo useradd --system --home-dir /opt/comicbaeqqer --shell /usr/sbin/nologin comicbaeqqer
sudo install -d -o comicbaeqqer -g comicbaeqqer /opt/comicbaeqqer /opt/comicbaeqqer/releases /opt/comicbaeqqer/data

# Release laden und prüfen
VERSION=0.1.0
BASE=https://github.com/toeck98/Comicbaeqqer/releases/download/v$VERSION
cd "$(mktemp -d)"
curl -fLO "$BASE/ComicBaeqqer-v$VERSION-linux-x64.tar.gz"
curl -fLO "$BASE/checksums.txt"
sha256sum --check --ignore-missing checksums.txt          # muss „OK“ melden

# Entpacken und aktivieren
sudo -u comicbaeqqer mkdir /opt/comicbaeqqer/releases/v$VERSION
sudo -u comicbaeqqer tar -xzf ComicBaeqqer-v$VERSION-linux-x64.tar.gz -C /opt/comicbaeqqer/releases/v$VERSION
sudo -u comicbaeqqer ln -sfn releases/v$VERSION /opt/comicbaeqqer/current.new
sudo -u comicbaeqqer mv -T /opt/comicbaeqqer/current.new /opt/comicbaeqqer/current   # atomar umschalten

# Konfiguration (siehe Beispiel oben); die Vorlage liegt im Release
sudo -u comicbaeqqer cp /opt/comicbaeqqer/current/appsettings.example.json /opt/comicbaeqqer/appsettings.Production.json
sudo -u comicbaeqqer "${EDITOR:-nano}" /opt/comicbaeqqer/appsettings.Production.json
```

Der Dienst braucht **Schreibrechte** auf `data/` und auf alle Freigaben, die nicht schreibgeschützt sind. Eine Freigabe mit
`"ReadOnly": true` braucht nur Leserechte.

### systemd-Unit

`/etc/systemd/system/comicbaeqqer.service` (Pfad von `dotnet` mit `command -v dotnet` prüfen):

```ini
[Unit]
Description=ComicBäqqer
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
User=comicbaeqqer
Group=comicbaeqqer
# „current“ ist ein Symlink: Eine neue Version wird durch Umlegen des Links und einen Neustart aktiv.
WorkingDirectory=/opt/comicbaeqqer/current
ExecStart=/usr/bin/dotnet /opt/comicbaeqqer/current/ComicBaeqqer.Web.dll
Restart=on-failure
RestartSec=5
TimeoutStopSec=30
KillSignal=SIGINT

Environment=ASPNETCORE_ENVIRONMENT=Production
Environment=ASPNETCORE_URLS=http://127.0.0.1:8080
Environment=ComicBaeqqer__DataDirectory=/opt/comicbaeqqer/data
# Hinter einem Reverse Proxy auf demselben Rechner: Weitergabe von Host/Schema/Adresse auswerten
Environment=ASPNETCORE_FORWARDEDHEADERS_ENABLED=true
# Optionale Datei für Geheimnisse und weitere Werte (Zeilen KEY=WERT, Rechte 600, Eigentümer root); der Strich macht sie optional
EnvironmentFile=-/opt/comicbaeqqer/comicbaeqqer.env

# Absicherung
NoNewPrivileges=true
PrivateTmp=true
ProtectHome=true
ProtectSystem=strict
# Alles, was beschrieben werden muss: der Installationsordner (Daten) und alle schreibbaren Freigaben
ReadWritePaths=/opt/comicbaeqqer /srv/comics

[Install]
WantedBy=multi-user.target
```

```bash
sudo systemctl daemon-reload
sudo systemctl enable --now comicbaeqqer
systemctl status comicbaeqqer
journalctl -u comicbaeqqer -f            # Log; die Protokolldateien liegen zusätzlich in data/logs
curl -I http://127.0.0.1:8080/           # lokal erreichbar?
```

Die Umgebungsvariablen in der Unit haben Vorrang vor der Datei `appsettings.Production.json`. Passen Freigaben nicht in
`ReadWritePaths`, scheitern Schreibzugriffe mit „Permission denied“; ergänze dann den Pfad.

`Restart=on-failure` startet die Anwendung nach einem Absturz (und später nach einem Update, das sie mit einem Fehlercode beendet)
neu. Ein normales `systemctl stop` bleibt gestoppt.

## Windows (Dienst)

### Voraussetzungen

* Windows Server 2019 / Windows 10 oder neuer (x64).
* **ASP.NET Core Runtime 10** (x64, von dotnet.microsoft.com). Das SDK ist nicht nötig.
* Optional **7-Zip** (`C:\Program Files\7-Zip\7z.exe`) für RAR/CB7/CBT.

### Verzeichnislayout

```
C:\ComicBaeqqer\
├── releases\
│   ├── v0.1.0\                      entpacktes Release-Archiv
│   └── v0.2.0\
├── current  ->  releases\v0.2.0     Junction (Verzeichnisverknüpfung) auf die aktive Version
├── appsettings.Production.json      Konfiguration des Servers (bleibt bei Updates)
└── data\                            Datenordner
```

### Einrichten (PowerShell als Administrator)

```powershell
$Version = "0.1.0"
$Base    = "C:\ComicBaeqqer"
$Url     = "https://github.com/toeck98/Comicbaeqqer/releases/download/v$Version"

New-Item -ItemType Directory -Force "$Base\releases", "$Base\data" | Out-Null

# Release laden und prüfen
$Zip = Join-Path $env:TEMP "ComicBaeqqer-v$Version-win-x64.zip"
Invoke-WebRequest "$Url/ComicBaeqqer-v$Version-win-x64.zip" -OutFile $Zip
Invoke-WebRequest "$Url/checksums.txt" -OutFile (Join-Path $env:TEMP "checksums.txt")
$Expected = ((Select-String -Path (Join-Path $env:TEMP "checksums.txt") -Pattern "win-x64.zip").Line -split '\s+')[0]
if ((Get-FileHash $Zip -Algorithm SHA256).Hash -ne $Expected) { throw "Die Prüfsumme stimmt nicht." }

# Entpacken und aktivieren (Junction)
Expand-Archive $Zip "$Base\releases\v$Version"
New-Item -ItemType Junction -Path "$Base\current" -Target "$Base\releases\v$Version" | Out-Null

# Konfiguration aus der Vorlage anlegen und bearbeiten
Copy-Item "$Base\current\appsettings.example.json" "$Base\appsettings.Production.json"
notepad "$Base\appsettings.Production.json"
```

Beispiel für die `appsettings.Production.json` unter Windows (Pfade mit doppeltem Rückwärtsschrägstrich):

```json
{
  "Urls": "http://127.0.0.1:8080",
  "ComicBaeqqer": {
    "DataDirectory": "C:\\ComicBaeqqer\\data",
    "FileAccess": {
      "Roots": [
        { "Name": "Comics", "Path": "D:\\Comics", "ReadOnly": false },
        { "Name": "Archiv", "Path": "\\\\nas\\archiv\\comics", "ReadOnly": true }
      ]
    },
    "Tools": { "SevenZip": { "Path": "C:\\Program Files\\7-Zip\\7z.exe" } },
    "Security": { "Authentication": "None" }
  }
}
```

### Dienst anlegen

ComicBäqqer erkennt, wenn es als Windows-Dienst startet (Name `ComicBaeqqer`), und verwendet dann den Programmordner als
Arbeitsordner. Mit einem eigenen Dienstkonto, das **Schreibrechte** auf `C:\ComicBaeqqer\data` und die Freigaben hat (nicht
„LocalSystem“; für Netzfreigaben ein Domänen- oder verwaltetes Dienstkonto):

```powershell
$Cred = Get-Credential        # Dienstkonto, z. B. DOMAENE\svc-comicbaeqqer
New-Service -Name "ComicBaeqqer" -DisplayName "ComicBäqqer" `
    -BinaryPathName "$Base\current\ComicBaeqqer.Web.exe" `
    -Description "ComicBäqqer: Comic-Archive im Browser taggen und verwalten" `
    -StartupType Automatic -Credential $Cred

# Bei Absturz oder Fehlerende neu starten (nach 5, 5 und 30 Sekunden); auch bei Beendigung mit Fehlercode
sc.exe failure ComicBaeqqer reset= 86400 actions= restart/5000/restart/5000/restart/30000
sc.exe failureflag ComicBaeqqer 1

# Schreibrechte für das Dienstkonto
icacls "$Base\data" /grant "$($Cred.UserName):(OI)(CI)M"

Start-Service ComicBaeqqer
Get-Service ComicBaeqqer
```

Ohne Dienstkonto-Abfrage (LocalSystem, nur für Tests) entfällt `-Credential`; mit `sc.exe` geht dasselbe:
`sc.exe create ComicBaeqqer binPath= "C:\ComicBaeqqer\current\ComicBaeqqer.Web.exe" start= auto`.
Umgebungsvariablen für den Dienst (z. B. Geheimnisse) setzt du in der Registry unter
`HKLM\SYSTEM\CurrentControlSet\Services\ComicBaeqqer`, Wert `Environment` (Mehrfach-Zeichenfolge, je Zeile `NAME=WERT`):

```powershell
Set-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\ComicBaeqqer" -Name Environment -Type MultiString `
    -Value @("ComicBaeqqer__Telemetry__Server__Authentication__Token=<token>")
```

Das Dienstkonto braucht das Recht „Anmelden als Dienst“ (lokale Sicherheitsrichtlinie, `secpol.msc`), sonst startet der Dienst mit
Fehler 1069 nicht. Das Anwendungs-Log liegt in `C:\ComicBaeqqer\data\logs`; scheitert schon der Start des Dienstes, nennt die
Windows-Ereignisanzeige (System) den Grund. Die Windows-Firewall muss den Port nur öffnen, wenn Browser den Dienst direkt erreichen
sollen; hinter einem Reverse Proxy auf demselben Rechner nicht.

## Docker und docker-compose

Das Image `ghcr.io/toeck98/comicbaeqqer` (Tags `X.Y.Z` und `latest`) enthält die Runtime, 7-Zip (`/usr/bin/7zz`) und
`libfontconfig1`. Es hat **keine** `appsettings.json`; die Konfiguration kommt aus Umgebungsvariablen.

* `/data` (Volume): Datenordner (`ComicBaeqqer__DataDirectory=/data` ist im Image voreingestellt).
* `/comics` (Volume): die Comic-Sammlung. In der Konfiguration werden **Freigaben** auf Pfade unterhalb von `/comics` eingetragen.
* Port **8080** (`ASPNETCORE_URLS=http://+:8080`). TLS und Anmeldung übernimmt der Reverse Proxy.

`docker-compose.yml`:

```yaml
services:
  comicbaeqqer:
    # Feste Versionsnummer statt „latest“: Updates und Rollbacks sind dann bewusste, nachvollziehbare Schritte.
    image: ghcr.io/toeck98/comicbaeqqer:0.1.0
    container_name: comicbaeqqer
    restart: unless-stopped
    ports:
      - "127.0.0.1:8080:8080"          # nur lokal; der Reverse Proxy leitet weiter
    environment:
      TZ: Europe/Berlin
      ASPNETCORE_FORWARDEDHEADERS_ENABLED: "true"
      # Freigaben (Name und Pfad innerhalb des Containers); weitere mit Index 1, 2, …
      ComicBaeqqer__FileAccess__Roots__0__Name: Comics
      ComicBaeqqer__FileAccess__Roots__0__Path: /comics
      ComicBaeqqer__FileAccess__Roots__0__ReadOnly: "false"
      ComicBaeqqer__Security__Authentication: "None"
    volumes:
      - ./data:/data
      - /srv/comics:/comics
    # Optional: als normaler Benutzer laufen, damit neue Dateien in /comics diesem Benutzer gehören und nicht root.
    # Der Benutzer braucht Schreibrechte auf ./data und /srv/comics.
    # user: "1000:1000"
```

```bash
docker compose up -d
docker compose logs -f comicbaeqqer
```

Weitere Einstellungen als Umgebungsvariablen: `ComicBaeqqer__Tools__SevenZip__Path` (voreingestellt), `ComicBaeqqer__Telemetry__…`
(siehe README). Statt vieler Variablen kannst du eine Datei mit `env_file:` einbinden, zum Beispiel `./comicbaeqqer.env` mit Zeilen
`NAME=WERT`; auch eine gemountete JSON-Datei ist möglich (z. B. `./appsettings.Production.json:/app/appsettings.Production.json:ro`
mit `ASPNETCORE_ENVIRONMENT=Production`).

**Update = Image-Tag wechseln**, **Rollback = alten Tag wieder eintragen**:

```bash
# Version in docker-compose.yml von 0.1.0 auf 0.2.0 ändern, dann:
docker compose pull
docker compose up -d
```

Die In-App-Aktionen „Aktualisieren“ und „Zurückgehen“ (Plan 16, 16.2) sind im Container ausgeschaltet; die Update-Prüfung und die
Anzeige des Changelogs unter *Einstellungen → System* funktionieren und nennen den Tag. Mit [Watchtower](https://containrrr.dev/watchtower/)
auf `latest` aktualisiert sich der Container von allein; das ist bequem, aber ohne vorherige Datensicherung nicht empfehlenswert.

## Reverse Proxy (Nginx, Caddy)

ComicBäqqer ist eine **Blazor-Server-Anwendung**: Die Oberfläche hängt an einer dauerhaften **WebSocket**-Verbindung (SignalR, Pfad
`/_blazor`). Der Reverse Proxy muss deshalb

1. den **WebSocket-Upgrade** durchreichen (HTTP/1.1, Header `Upgrade` und `Connection`),
2. **lange Zeitlimits** erlauben (die Verbindung ist stundenlang offen und oft still),
3. nicht puffern und
4. große Uploads zulassen (Cover-Bilder, Standard bis 20 MB).

Fehlt der Upgrade, lädt die Seite, aber Klicks bewirken nichts oder es erscheint ständig „Verbindung wird wiederhergestellt“.

### Nginx

```nginx
map $http_upgrade $connection_upgrade {
    default upgrade;
    ''      close;
}

server {
    listen 80;
    server_name comics.example.org;
    return 301 https://$host$request_uri;
}

server {
    listen 443 ssl;
    http2 on;
    server_name comics.example.org;

    ssl_certificate     /etc/letsencrypt/live/comics.example.org/fullchain.pem;
    ssl_certificate_key /etc/letsencrypt/live/comics.example.org/privkey.pem;

    client_max_body_size 64m;

    # Anmeldung im Proxy, solange ComicBäqqer selbst keine Anmeldung verlangt (Datei mit „htpasswd“ anlegen)
    auth_basic           "ComicBäqqer";
    auth_basic_user_file /etc/nginx/comicbaeqqer.htpasswd;

    location / {
        proxy_pass         http://127.0.0.1:8080;
        proxy_http_version 1.1;
        proxy_set_header   Upgrade           $http_upgrade;
        proxy_set_header   Connection        $connection_upgrade;
        proxy_set_header   Host              $host;
        proxy_set_header   X-Real-IP         $remote_addr;
        proxy_set_header   X-Forwarded-For   $proxy_add_x_forwarded_for;
        proxy_set_header   X-Forwarded-Proto $scheme;
        proxy_buffering    off;
        proxy_read_timeout 3600s;
        proxy_send_timeout 3600s;
    }
}
```

### Caddy

Caddy erledigt TLS-Zertifikate und den WebSocket-Upgrade von selbst. `Caddyfile`:

```caddyfile
comics.example.org {
    # Anmeldung im Proxy (Passwort-Hash mit „caddy hash-password“ erzeugen)
    basic_auth {
        benutzer $2a$14$HIER_DEN_HASH_EINTRAGEN
    }

    request_body {
        max_size 64MB
    }

    reverse_proxy 127.0.0.1:8080 {
        flush_interval -1
    }
}
```

Läuft der Proxy auf demselben Rechner, ist `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (siehe Unit bzw. Compose-Datei) richtig; läuft er
auf einem anderen Rechner, muss ASP.NET Core dessen Adresse als vertrauenswürdig kennen (Einstellungen von `ForwardedHeadersOptions`),
sonst werden die Weitergabe-Header ignoriert. Die Anwendung funktioniert auch ohne sie; es geht nur um Adresse und Schema in Protokollen.

## Updates und Rollback

**In der Anwendung:** *Einstellungen → System* zeigt die installierte Version, die Betriebsart, die Schema-Versionen von Einstellungen
und Datenbank und die veröffentlichten Versionen mit Changelog. „Jetzt nach Updates suchen“ fragt GitHub, mit dem Schalter „Beim
Start und danach täglich nach einer neuen Version suchen“ geschieht das automatisch (Standard: aus; ohne Schalter fragt ComicBäqqer
nie von selbst im Netz nach). Bei einer neuen Version erscheint in der Kopfzeile „Neue Version vX.Y.Z“. Das Ein-Klick-Update und der
Rollback in der Anwendung (Plan 16, Schritte U4–U8) sind noch nicht umgesetzt; bis dahin gilt das Folgende.

### Datensicherung vor jedem Versionswechsel

Bis die automatische Sicherung der Anwendung vorhanden ist (Plan 16, U5), sichere `settings.json` und `comicbaeqqer.db` selbst,
**bei gestopptem Dienst** (die Datenbank hat Begleitdateien `-wal`/`-shm`, die mit müssen):

```bash
sudo systemctl stop comicbaeqqer
sudo -u comicbaeqqer mkdir -p /opt/comicbaeqqer/data/backups/vor-0.2.0
sudo -u comicbaeqqer cp -a /opt/comicbaeqqer/data/settings.json /opt/comicbaeqqer/data/comicbaeqqer.db* /opt/comicbaeqqer/data/backups/vor-0.2.0/
```

Warum das wichtig ist: Eine neue Version kann Einstellungen oder Datenbank so umbauen (neue **Schema-Version**), dass die alte Version
sie nicht mehr lesen kann. Die Seite „System“ weist bei einer solchen Version darauf hin. Ohne Schemaänderung ist der Rückweg
einfach; mit Schemaänderung brauchst du für den Rückweg die Sicherung.

### Linux: neue Version einspielen

```bash
VERSION=0.2.0        # Archiv laden und prüfen wie bei der Einrichtung
sudo -u comicbaeqqer mkdir /opt/comicbaeqqer/releases/v$VERSION
sudo -u comicbaeqqer tar -xzf ComicBaeqqer-v$VERSION-linux-x64.tar.gz -C /opt/comicbaeqqer/releases/v$VERSION

sudo systemctl stop comicbaeqqer
sudo -u comicbaeqqer ln -sfn releases/v$VERSION /opt/comicbaeqqer/current.new
sudo -u comicbaeqqer mv -T /opt/comicbaeqqer/current.new /opt/comicbaeqqer/current
sudo systemctl start comicbaeqqer
journalctl -u comicbaeqqer -n 50
```

**Rollback:** denselben Umschalt-Block mit der alten Version (`v0.1.0`) ausführen. Hat die neue Version das Schema geändert, vorher
`settings.json` und `comicbaeqqer.db` aus der Sicherung zurückkopieren (alte `-wal`/`-shm`-Dateien dabei löschen).

Alte Versionen unter `releases/` bleiben liegen; lösche sie von Hand, wenn sie nicht mehr gebraucht werden (nie die Version, auf die
`current` zeigt).

### Windows: neue Version einspielen

```powershell
$Version = "0.2.0"       # Archiv laden, prüfen und nach "$Base\releases\v$Version" entpacken wie bei der Einrichtung
Stop-Service ComicBaeqqer
cmd /c rmdir "$Base\current"          # entfernt nur die Junction, nicht den Inhalt
New-Item -ItemType Junction -Path "$Base\current" -Target "$Base\releases\v$Version" | Out-Null
Start-Service ComicBaeqqer
```

Rollback: dasselbe mit der alten Versionsnummer. Entpacke nie in den laufenden Ordner: Die DLLs der laufenden Version sind gesperrt,
deshalb bekommt jede Version ihren eigenen Ordner.

### Docker

Tag in der `docker-compose.yml` ändern und `docker compose pull && docker compose up -d` ausführen (Rollback: alten Tag eintragen).
Für die Sicherung `docker compose stop` und den Ordner `./data` kopieren.

## Fehlersuche

| Beobachtung | Ursache und Abhilfe |
|---|---|
| Der Proxy meldet 502/504 | Der Dienst läuft nicht oder lauscht anderswo: `systemctl status comicbaeqqer`, Port in `ASPNETCORE_URLS` und Proxy vergleichen. |
| Die Seite lädt, Klicks wirken nicht, „Verbindung wird wiederhergestellt“ | Der Proxy reicht WebSockets nicht durch (Upgrade-Header) oder trennt nach kurzer Zeit (Zeitlimits erhöhen, Puffern aus). |
| Oben steht „Es sind keine Freigaben konfiguriert“ | Die Konfigurationsdatei wurde nicht gefunden oder ist leer. Die Einstellungsseite listet die Dateien und ihren Zustand; im Start-Log steht der erwartete Pfad. |
| Einstellungen oder Datenbank sind nach einem Update „weg“ | `DataDirectory` ist nicht absolut und zeigt in den Release-Ordner. Absoluten Pfad eintragen und die Dateien aus dem alten Release-Ordner in diesen Ordner verschieben. |
| „Permission denied“ beim Speichern | Dienstkonto hat keine Schreibrechte auf `data/` oder die Freigabe, unter systemd fehlt der Pfad in `ReadWritePaths`. |
| RAR/CB7/CBT „nicht unterstützt“ | 7-Zip fehlt oder `ComicBaeqqer:Tools:SevenZip:Path` stimmt nicht (`/usr/bin/7zz`, bei p7zip `/usr/bin/7z`). |
| Windows-Dienst startet nicht (Fehler 1053) | Falscher Pfad oder fehlende ASP.NET Core Runtime 10; die Ereignisanzeige nennt den Grund. |
| Die Update-Prüfung meldet „GitHub ist nicht erreichbar“ | Der Server darf `api.github.com` (HTTPS) nicht erreichen (Firewall/Proxy), oder das Anfragelimit von GitHub ist erschöpft; später erneut versuchen. |

## Automatische Selbstrückschaltung nach fehlgeschlagenem Update (Gesundheitsprüfung)

Beim Umschalten per In-App-Update oder Rollback schreibt ComicBäqqer `<DataDirectory>/update-state.json` mit `"confirmed": false` und `"failedAttempts": 0`. Sobald die neue Version erfolgreich gestartet ist, setzt sie `"confirmed": true`.

Über ein kurzes `ExecStartPre`-Skript in der systemd-Unit (z. B. `ExecStartPre=/opt/comicbaeqqer/check-update-state.sh`) schaltet der Server nach **3 fehlgeschlagenen Starts** ohne Bestätigung automatisch `current` auf `previousVersion` zurück:

```bash
#!/usr/bin/env bash
set -euo pipefail
BASE="/opt/comicbaeqqer"
STATE="$BASE/data/update-state.json"
[ -f "$STATE" ] || exit 0

CONFIRMED=$(jq -r '.confirmed // true' "$STATE")
[ "$CONFIRMED" = "true" ] && exit 0

ATTEMPTS=$(jq -r '.failedAttempts // 0' "$STATE")
PREV=$(jq -r '.previousVersion // ""' "$STATE")
ATTEMPTS=$((ATTEMPTS + 1))

if [ "$ATTEMPTS" -ge 3 ] && [ -n "$PREV" ] && [ -d "$BASE/releases/v$PREV" ]; then
  ln -sfn "releases/v$PREV" "$BASE/current.next"
  mv -T "$BASE/current.next" "$BASE/current"
  jq --argjson n "$ATTEMPTS" '.failedAttempts = $n | .confirmed = true | .rolledBack = true' "$STATE" > "$STATE.tmp"
  mv "$STATE.tmp" "$STATE"
else
  jq --argjson n "$ATTEMPTS" '.failedAttempts = $n' "$STATE" > "$STATE.tmp"
  mv "$STATE.tmp" "$STATE"
fi
```

Damit startet der Dienst auch nach einem fehlerhaften Update nach maximal drei Startversuchen automatisch wieder mit der vorherigen funktionierenden Version.
