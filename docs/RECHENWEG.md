# So wird gerechnet

Grundlage sind 41 eigene Flüge (M30T und M4T, rund 8 Stunden in der Luft) und geprüfte Quellen. Zahlen und Quellen stehen in den [Grundlagen](GRUNDLAGEN.md).

## Was die Seite zeigt

Eine Seite zeigt für jede fliegende Drohne:

- **Umkehren in etwa 4 min**: Zeit bis zur Umkehr beim jetzigen Kurs
- **Zuhause noch 38 %**: Akku bei der Landung, wenn ihr jetzt umkehrt, vorsichtig gerechnet
- **Umkehrgrenze auf der Karte**: Bis zu dieser Linie reicht der Akku nach vorsichtiger Rechnung, um mit dem Mindestakku (voreingestellt 25 %) zurückzukommen

**Rot** heißt: Nach vorsichtiger Rechnung ist der Umkehrpunkt erreicht. Während der Erprobung ist das nur zum Mitlesen. Es entscheiden der Pilot und die Warnungen von DJI. **Kein Rot ist keine Freigabe.**

## Rechenweg

Einheiten: Meter, Sekunden, m/s, Prozentpunkte. Wind als Vektor in die Richtung, in die die Luft strömt.

**Grundsatz:** Jede Eingabe darf die Reichweite nur verkürzen. Unbekannt ist nie 0.

1. **Verbrauch** `h = Schweben × max(1,10; 1,05 · k)`, bei der M300 `max(1,25; 1,05 · k)`, weil eigene Daten fehlen. `k` steht in Schritt 7.
2. **Leistungskurve** über der Geschwindigkeit in der Luft `va`, mit `x = va / Vr`:
   `P = 1 − a·x² + b·max(1; ρ/1,225)^1,5·x³`. `ρ` ist die Luftdichte. Kalte Luft kostet mehr, warme bringt nie einen Vorteil.
3. **Gegenwind auf dem Heimweg** `H = max(7; Gegenwindanteil der Vorhersage + Zuschlag)`. Rückenwind zählt negativ und wird nie angerechnet. Zuschlag 3,3 m/s (Vorhersage bis 6 h alt), 3,5 (bis 12 h), danach 3,9. Nach 24 h oder ohne Vorhersage gilt `H` mindestens 10. Die letzte bekannte Vorhersage zählt weiter, damit ein Ausfall die Reichweite nie vergrößert. Ein vom Controller abgelesener Wind kann den Wert nur erhöhen.
4. **Kosten pro Meter**: Geschwindigkeit über Grund `g = min(15; √(cap² − quer²) − H)`, Geschwindigkeit in der Luft `va = √((g + H)² + quer²)`, Kosten `e = h·P(va) / (60·g)`. Gerechnet wird mit schneller und mit normaler Fluggeschwindigkeit, der **schlechtere** Wert gilt. Bleiben weniger als 3 m/s über Grund: „Kein sicherer Rückweg“.
5. **Rückkehr und Landung**: Steigen auf Rückkehrhöhe (4 m/s, 32 % Mehrverbrauch), Sinken (3 m/s), 40 s Landung.
6. **Akkuanzeige**: 1 Punkt Abzug für die Rundung, bei Akkupaaren 2. Ein Prozent hält nicht immer gleich lang: Die M4T fällt über 80 % schneller, unter 40 % wird mit 5 % Aufschlag gerechnet.
7. **Mitlernen im Flug**: `U` verbrauchte und `M` erwartete Punkte der letzten 8 Minuten, ab `U ≥ 5`: `ln k = ln(U/M) · w / (w + 1/0,15²)` mit `w = 1 / (0,06² + (0,6/U)²)`. `k` darf im Flug nur steigen, höchstens auf 1,6, und bleibt bis zur Landung.
8. **Vorausschau**: Position und Akku werden um Datenalter + 20 s Reaktionszeit weitergerechnet.
9. **Linie**: 72 Richtungen vom Startpunkt. Je Richtung der größte Abstand, bei dem Weg dorthin, Heimweg und Landung mindestens den Mindestakku übrig lassen. Berührt die Drohne in der Vorausschau die Linie, wird es rot.

10. **Werte der Drohne** zählen zusätzlich und können die Reichweite nur verkürzen:
    - Der gemessene Wind (Mittelwert der letzten 2 Minuten, 2 m/s Zuschlag, Richtung ± 22,5°) steht neben der Vorhersage, der schlechtere Wert gilt.
    - Rechnet die Drohne selbst mit einem teureren Rückflug, gilt ihr Wert.
    - Ein kalter Akku erhöht den Mindestakku: unter 15 °C 5 Punkte, unter 10 °C 10 Punkte. Einzige Lockerung: Fehlt die Vorhersage und damit die Lufttemperatur, reicht ein Akku ab 20 °C als Nachweis, dass keine Kältereserve nötig ist.
    - Liegen zwei Akkus eines Paares 10 Punkte oder mehr auseinander, gilt das als Akku-Ausfall.

**Zustände**, der strengste gilt:

| Zustand | Bedingung |
|---|---|
| Akku-Ausfall möglich, sofort landen | Anzeige fällt um 10 Punkte oder mehr in 15 s und bleibt dort. Zahl und Linie verschwinden, in jeder Entfernung |
| Jetzt umkehren (rot) | „Zuhause noch“ unter dem Mindestakku oder kein sicherer Rückweg, weiter als 500 m entfernt. Bleibt rot, auch ohne Daten. Endet auf dem Heimflug oder bei 5 Punkten Reserve |
| Keine Daten | Messwert älter als 30 s. Jenseits von 500 m selbst ein Grund zur Umkehr |
| Heimflug | Mindestens 5 m/s Annäherung über 20 s. Ab jetzt zählt der gemessene Verbrauch: über die Strecke (ab 5 verbrauchten Punkten) und laut DJI (ab 60 s), der schlechtere gilt. Bis dahin „wird gemessen“ |
| Bald umkehren (gelb) | Rot in höchstens 2 Minuten beim jetzigen Kurs |
| Landereserve erreicht | Unter dem Mindestakku, aber näher als 500 m. Ruhiger Hinweis ohne Alarm |
| Keine Aussage | Akkustand, Höhe oder Startpunkt fehlen, oder der Drohnentyp ist unbekannt. Nie als „nicht in der Luft“ |

**Wann ein Flug beginnt und endet:**

- In der Luft ist eine Drohne über 2 m Höhe, oder wenn sie eine Restflugzeit meldet und mehr als 100 m entfernt ist. Die Restflugzeit kommt nur bei laufenden Motoren.
- Gelandet ist sie nahe dem Startpunkt, wenn sie tief steht und keine Restflugzeit mehr meldet. Weiter weg zusätzlich nur mit bekannter Höhe und mindestens 15 % Akku, denn bei leerem Akku ist die Restflugzeit auch in der Luft 0.
- Nach einer langen Datenlücke geht derselbe Flug weiter. Ein Akku-Ausfall und ein erhöhter Verbrauch bleiben gemerkt.
- Startet sie an anderer Stelle neu, zählt der neue Startpunkt, den die Drohne selbst meldet.
- Bis zu drei zu niedrige Akkuwerte in Folge gelten als falsch, wenn der Wert danach wieder steigt.
- Rot bleibt auch, wenn eine neue Vorhersage kommt. Es endet nur auf dem Heimflug, bei 5 Punkten Reserve oder wenn ihr die Einstellungen ändert.

Startwerte:

| | M30T | M4T | M300 |
|---|---|---|---|
| Schweben, %/min | 2,95 (gemessen) | 3,05 (gemessen, unter 80 %) | 2,33 bis 700 g Zuladung, sonst 3,23 (DJI) |
| `a` / `b` | 0,816 / 0,908 | 0,984 / 0,992 | 0,816 / 0,908 |
| `Vr`, m/s | 14 | 14 | 14 |
| schnell / normal, m/s | 23 / 17 | 21 / 17 | 23 / 17 |
| Akku | Paar | einzeln | Paar |

Unbekannte Zuladung der M300 zählt als schwer.

**Mindestakku:** 25 %, einstellbar, nie unter 20 %. Zuschlag bei Kälte, abschaltbar: M30T und M300 +3 unter 5 °C, +5 unter 0 °C. M4T +5 unter 10 °C, +10 unter 0 °C, weil ihr Akku nicht selbst heizt. Das ist eine eigene Wahl. Für ausgekühlte Akkus legt die Recherche eher das Doppelte nahe.

**Nachgerechnet an einem langen Flug** (M30T, mit Rückenwind hinaus, gegen den Wind zurück, 10-Sekunden-Abfrage und 20 s Reaktionszeit):

| Vorhersage | Rot bei | Zuhause mit etwa |
|---|---|---|
| Archivwert dieses Tages (7,6 m/s in 80 m) | 66 %, 2,5 km | 44 % |
| 40 oder 70 % zu niedrig, oder Windstille | 63 %, 3,2 km | 34 % |
| um 180° verdreht | 65 %, 2,9 km | 42 % |
| keine Vorhersage | 67 %, 2,3 km | 46 % |

Zwei Einschränkungen: Der Archivwert ist genauer als eine Vorhersage vor dem Start, deshalb die Zeilen mit falscher Vorhersage. Und `Vr = 14` wurde in Kenntnis dieses Flugs gewählt, der Flug ist also kein unabhängiger Beweis.

**Alle anderen Flüge:** kein Fehlalarm.

**Simulation** (angenommene Fehler): Wer bei Rot umkehrt, landet im Mittel mit 50 bis 60 %. Unter 20 % landet höchstens 1 von 70 Flügen. Ist der Wind 5 m/s stärker als vorhergesagt, ist es jeder vierte. Kehrt die Besatzung erst nach 2 Minuten um, etwa jeder zehnte.

Die gedruckte Umkehrkarte schneidet bei geraden Flügen **etwa gleich gut** ab. Der Gewinn der Anzeige liegt darin, dass niemand rechnen muss, dass sie schwache Akkus und den Kurs berücksichtigt und dass sie von selbst warnt.

## Aufbau

Ein Programm (C#, .NET 10) auf einem Windows-PC oder Raspberry Pi 5 im Fahrzeug. Alle Arbeitsplätze öffnen es im Browser (Vue 3).

- **Ein Rechenkern** (`src/FlightTime.Core`) mit allen Formeln und Texten, ohne Netz und ohne Uhr. Der Server rechnet einmal pro Sekunde für alle, die Seiten zeigen nur an. So sieht jeder dasselbe.
- **Der Server** holt Messwerte (fliegende Drohnen alle 5 s, sonst alle 15 s) und Wind, zeichnet die Grenze in UAV-BOS und meldet sich beim Einsatztagebuch. Er arbeitet weiter, auch wenn keine Seite offen ist.
- **Kommt nichts mehr an, zählt nichts mehr:** Meldet sich der Server 4 s nicht, verschwinden alle beruhigenden Werte. Alarme bleiben stehen, auch nach einem Neustart, bis der Server die Drohne wieder gelesen hat. Das Einsatztagebuch sagt ebenfalls, wenn keine Meldungen kommen.
- **Die Uhr von UAV-BOS zählt**, nicht die des Rechners. Ein Pi ohne Netz startet oft mit falscher Zeit.
- **UAV-BOS ist der Rekorder.** Fertige Flüge werden nach der Landung aus dem Flugbuch geholt, auch wenn das Programm während des Flugs nicht lief.
- **Gespeichert** (SQLite, Ordner `daten`) werden Meter ab Startpunkt, der auf 0,1° gerundete Ort und die damals bekannte Vorhersage, nie der genaue Startpunkt. Key und Token verlassen den Server nicht wieder.
- **Mehrere Einheiten:** Jede hat ihre eigene Installation.

Geprüft ist der Kern mit 57 erfundenen Fällen (im Repo) und 38 echten Flügen (nicht im Repo).

Fallstricke in den UAV-BOS-Daten, die der Kern abfängt:

- `height_m` ist die Höhe über dem Startpunkt, `elevation_m` die über dem Ellipsoid.
- `recorded_at` ist die Empfangszeit. Nach schlechter Verbindung kommen alte Werte gebündelt im Abstand unter 1 s nach.
- Der Startpunkt kann nach Empfangslücken falsch sein. Er wird mit `home_distance_m` geprüft. Passt er nicht, wird ohne Linie nur mit der Entfernung gerechnet.
- Die Restflugzeit heißt: Zeit bis etwa 0 % beim jetzigen Verbrauch. Sie sagt nichts über den Rückweg.

## Was das Programm nicht kann

- **Böen, Gewitter und Fronten** erkennt es nicht. Ab rund 10,5 m/s mittlerem Wind zeigt es keinen sicheren Rückweg mehr.
- **Einen langsameren Heimflug bei schwachem Akku** kennt es nicht. Die ältere M210 begrenzte nach einem Akku-Ausfall die Neigung und kam gegen den Wind nicht mehr heim. Ob M30T, M4T und M300 das auch tun, sagt DJI nicht.
- **Zuladung, Regen und Vereisung** kennt es nicht. Den Mehrverbrauch merkt es erst nach einigen Minuten im Flug.
- **Spannungseinbrüche** kalter oder alter Akkus sieht es nicht, nur Prozentwerte.
- **Ohne offene Seite** (oder das Einsatztagebuch) warnt es niemanden.
- **Bewiesen ist wenig:** Es gibt genau einen langen Flug gegen starken Wind, mit einer M30T. Für M4T und M300 ist der Heimweg gerechnet, nicht gemessen.

Aus der Erprobung kommt ein Drohnentyp frühestens nach 10 Heimflügen über 500 m gegen mindestens 4 m/s Wind, davon 3 mit hoher Geschwindigkeit, ohne einen einzigen zu späten Alarm. Selbst 20 fehlerfreie Heimflüge ließen noch bis zu 14 % Fehlerrate zu. Im bisherigen Tempo dauert das für eine Einheit allein Jahre.
