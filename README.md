> [!WARNING]
> **Beta: noch nicht für den Einsatz gedacht.** Bitte testet das Programm bei Diensten und Übungen. Es gibt keine Garantie, dass es fehlerfrei läuft oder dass die Zahlen stimmen.

# Drohnen Flugzeit Kalkulation

Wie weit kann die Drohne noch fliegen und **sicher zurückkommen**? Das Programm rechnet das live aus Akkustand, Position, Kurs und Windvorhersage und zeigt es auf einer Karte. Es läuft auf einem Windows-PC oder Raspberry Pi im Fahrzeug, alle Arbeitsplätze im selben Netz öffnen es im Browser.

> **Beta. Erprobung, nur zum Mitlesen.** Es gelten die Warnungen von DJI und die Entscheidung des Piloten. Kein Rot ist keine Freigabe.

Warum das nötig ist: Mit Rückenwind hinaus kostet ein Kilometer rund 2 bis 3 % Akku, gegen denselben Wind zurück fast 8 % (gemessen mit einer M30T).

## Was es kann

- **Live:** Zeit bis zur Umkehr, Akku bei der Landung und die Umkehrgrenze auf der Karte, für jede fliegende Drohne. Die Grenze wird kleiner, während der Akku leer wird
- **Umkehrgrenze in UAV-BOS:** auf Wunsch als Fläche in einer gewählten Mission, alle 20 Sekunden erneuert, auf einer eigenen Ebene
- **Einsatztagebuch:** Hinweis zur Umkehr im laufenden Einsatz und auf dem Lagemonitor, die Akkunummer wird aus dem Eintrag beim Start gelernt (ab Version 1.1.8, zurzeit als [Beta](https://github.com/denni95112/drohnen-einsatztagebuch/releases))
- **Akkus:** erkennt sie an der Seriennummer und warnt, wenn einer eines Paares ausfällt
- **Auswertung:** prüft nach jedem Flug, ob vorsichtig genug gerechnet wurde, und vergleicht die Akkus
- **Nachspielen:** eigene und erfundene Flüge noch einmal ansehen, auch mit falscher Windvorhersage
- **[Umkehrkarte](docs/Umkehrkarte.pdf):** Faustregel zum Ausdrucken, ohne Technik

Werte gibt es für Matrice 30T, Matrice 4T und Matrice 300. Die Daten kommen aus UAV-BOS, der Wind vom Deutschen Wetterdienst (ICON-D2) über [Open-Meteo](https://open-meteo.com), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/deed.de), nur nichtkommerziell kostenlos. Karte: © OpenStreetMap-Mitwirkende, [ODbL 1.0](https://opendatacommons.org/licenses/odbl/1-0/). An Open-Meteo geht nur der auf rund 10 km gerundete Ort.

## Installieren
Am einfachsten mit [drohnen-programme](https://github.com/denni95112/drohnen-programme): Dort wählst du aus, welche der vier Programme auf dem Rechner laufen sollen. Es richtet sie als Dienst ein und kümmert sich um Updates.

Von Hand geht es auch: Paket unter „Releases“ laden, entpacken, `LIESMICH.txt` lesen. Danach im Browser `http://<Rechner>:5080` öffnen, ein Passwort festlegen und unter „Einstellungen“ Adresse und Key von UAV-BOS eintragen.

.NET muss nicht installiert sein:

| | |
|---|---|
| **Windows** (10 oder 11) | ZIP entpacken, zum Beispiel nach `C:\Flugzeit`, dann „Dienst einrichten.bat“ als Administrator ausführen |
| **Raspberry Pi** (4 oder 5, 64-Bit) oder Linux-PC | `tar xzf flugzeit-*.tar.gz`, in den Ordner wechseln, `sudo ./install.sh` |

„Speichern und prüfen“ nennt fehlende Rechte.

| Recht des API-Keys | wofür |
|---|---|
| `devices:read`, `telemetry:read` | Live-Anzeige |
| `flightbooks:read` | Auswertung |
| `missions:read`, `map_elements:write` | Umkehrgrenze in UAV-BOS (freiwillig) |

**Gut zu wissen**

- Das Programm braucht Internet: für UAV-BOS, den Wind und die Karte.
- Im Netz des Fahrzeugs läuft es über HTTP. Gib den Port nicht im Router frei.
- Über HTTP erlauben Browser nicht, dass der Bildschirm von selbst anbleibt. Stell das am Tablet ein.
- Vorführung mit erfundenen Flügen: „Vorfuehrung starten.bat“ oder `./Flugzeit --demo --urls=http://*:5081`.

## Für Entwickler

.NET SDK 10 und Node ab 22.

```sh
cd web && npm ci && npm run build && cd ..      # Oberfläche nach src/FlightTime.Server/wwwroot
dotnet test                                     # Rechnung, Server mit nachgebautem UAV-BOS (rund 2 min)
dotnet run --project src/FlightTime.Server -- --demo   # http://localhost:5080
cd web && npm run dev                           # Oberfläche mit sofortiger Aktualisierung, Daten vom laufenden Server
node tests/ui/ui.js                             # Oberfläche im Browser prüfen (Playwright)
tools/package.sh                                # Pakete nach dist/
dotnet run --project tools/Replay -- <Ordner>   # echte Flüge aus einem privaten Ordner nachrechnen, gibt nur Summen aus
```

| Ordner | Inhalt |
|---|---|
| `src/FlightTime.Core` | Alle Formeln und die Texte der Anzeige, ohne Netz und ohne Uhr |
| `src/FlightTime.Server` | UAV-BOS, Wind, Einsatztagebuch, Auswertung, Anmeldung |
| `web` | Oberfläche (Vue 3), rechnet nichts selbst |
| `docs` | [Rechenweg](docs/RECHENWEG.md), [Grundlagen: Messwerte und Quellen](docs/GRUNDLAGEN.md) |

**Neue Version:** Nummer in `Directory.Build.props` erhöhen, Abschnitt mit „Neu“, „Geändert“, „Behoben“ in `CHANGELOG.md` ergänzen (steht auch im Programm und im Release), dann `git tag <Version>` und den Tag pushen. GitHub testet, baut und legt das Release an, mit `-beta.1` im Namen als Vorabversion.

**Keine echten Flugdaten einchecken.** Positionen, Einsatzdaten und Zugänge bleiben außerhalb dieses Repos. Alle Beispiele hier sind erfunden.

## Die anderen Programme
- [Gewässer-Drift](https://github.com/denni95112/gewaesser-drift): Wo treibt eine Person oder ein Gegenstand? Kanäle, Tideems, Dollard und Emsmündung
- [Abgesucht-Karte](https://github.com/denni95112/abgesucht-karte): Was haben die Kameras der Drohnen schon gesehen, und wo ist noch eine Lücke?
- [Land-Suche](https://github.com/denni95112/land-suche): Wo wird eine vermisste Person an Land zuerst gesucht, und welche Busse und Bahnen kann sie genommen haben?

## Lizenz
[MIT](LICENSE). Fremde Bestandteile stehen in [LIZENZEN.txt](packaging/LIZENZEN.txt), Datenquellen weiter oben.
