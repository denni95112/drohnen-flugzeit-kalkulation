# Änderungen

## 0.3.0-beta.2 (01.01.2027)

### Behoben

- **Anzeige bei der Landung:** Direkt am Startpunkt zieht das Programm den Rückflugbedarf der Drohne nicht mehr ab. Bisher stand bei einer Landung mit 30 % dort „Zuhause noch 19 %“. Ab 50 m Entfernung bleibt alles so vorsichtig wie vorher

## 0.3.0-beta.1 (30.12.2026)

Erste Version auf GitHub, als Beta zum Erproben mit mehreren Einheiten.

### Neu

- **Updates:** Unter „Einstellungen“ steht, ob es eine neue Version gibt. Installiert wird nur auf Klick, und nicht, solange eine Drohne fliegt. Vorher werden die Daten gesichert, und startet die neue Version nicht, läuft die vorige weiter
- Installieren mit [drohnen-programme](https://github.com/denni95112/drohnen-programme): alle vier Programme zur Auswahl
- Pakete auch für gewöhnliche Linux-Rechner (x64)
- „Über die App“ mit Autor, Kontakt und Lizenz, und dieses Changelog im Programm

## 0.2.0 (26.12.2026)

Umkehrgrenze in UAV-BOS mit der neuen Schnittstelle vom 25.12.2026:

### Geändert

- Es bleibt dieselbe Fläche und wird nur geändert: kein Flackern, keine doppelten oder vergessenen Grenzen
- Alle 20 statt 45 Sekunden neu und nur noch für 60 statt 90 Sekunden im Voraus gerechnet. Die Grenze wird dadurch genauer
- „Bald umkehren“ steht im Namen, die Fläche wird orange und dicker. Bei Rot, ohne Daten und nach der Landung ist sie ausgeblendet
- Eigene Ebene „Umkehrgrenzen“ auf der Missionskarte: Jeder kann sie ein- und ausblenden
- Mit einem älteren UAV-BOS geht es weiter wie bisher

Noch nicht geprüft: das Zeichnen in das echte UAV-BOS.

## 0.1.0 (24.12.2026)

Erste Version als eigenes Programm für Windows und Raspberry Pi. **Erprobung, nur zum Mitlesen.**

### Neu

- Live-Anzeige für alle fliegenden Drohnen: Zeit bis zur Umkehr, Akku bei der Landung, Umkehrgrenze auf der Karte
- Umkehrgrenze als Fläche in einer UAV-BOS-Mission, laufend erneuert
- Hinweise im Einsatztagebuch (ab 1.1.8) und auf dem Lagemonitor, Akkunummer aus dem Eintrag beim Start
- Auswertung: Rückflug-Check, Vergleich der Akkus, Zyklen gegen die Grenze von DJI
- Werte der Drohne aus UAV-BOS: gemessener Wind, Rückflugbedarf, Einzelakkus. Akkus werden an der Seriennummer erkannt, die Zyklen kommen von selbst
- Flüge nachspielen, Umkehrkarte zum Ausdrucken, Vorführung mit erfundenen Flügen

Noch nicht geprüft: das Zeichnen in das echte UAV-BOS und der Betrieb auf einem echten Raspberry Pi und Windows-PC.
