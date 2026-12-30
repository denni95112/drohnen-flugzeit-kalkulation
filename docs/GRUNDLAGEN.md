# Grundlagen

Kennzeichnung: **[M]** an eigenen Flügen gemessen, **[Q]** aus einer Quelle, **[R]** selbst gerechnet, **[W]** eigene Wahl.

## 1. Eigene Messwerte

41 Flüge im Flugbuch mit M30T und M4T, davon 39 mit Telemetrie, rund 8 Stunden in der Luft, ein Messwert alle 2 s. Die Daten selbst liegen nicht in diesem Repo.

| Messung | M30T | M4T |
|---|---|---|
| Schweben über 90 % | 2,8 %/min | 4,2 %/min |
| Schweben 80 bis 90 % | 2,9 | 3,45 |
| Schweben 50 bis 80 % | 2,7 bis 2,9 | 3,1 bis 3,2 |
| Schweben unter 50 % | 3,0 bis 3,1 | 2,9 bis 3,0 |
| Streuung zwischen Flügen | 5 bis 8 %, ein Ausreißer mit 4,5 %/min | 5 bis 8 % |

**Vergleichsflug** mit Hin- und Rückweg im Wind (M30T, 50 m über Startpunkt, Vorhersage 7,6 m/s Wind in 80 m Höhe):

| | Hinweg mit Rückenwind | Rückweg gegen den Wind |
|---|---|---|
| Geschwindigkeit über Grund | 16 bis 17 m/s | 15 m/s |
| Verbrauch | 2,3 bis 3,2 %/km | 7,9 %/km |
| Verbrauch gegenüber Schweben | etwa gleich | 2,4-fach |

DJIs Restflugzeit war bei der Umkehr mehr als doppelt so lang, wie der Akku auf dem Rückweg wirklich hielt.

**DJIs Restflugzeit** verrät den momentanen Verbrauch: `60 × Prozent / Restzeit` in %/min. Auf dem Rückweg ergab das 7,18, gemessen waren 7,14. Der Wert reagiert in 10 bis 30 s, die ganzzahlige Prozentanzeige braucht dafür Minuten. Über alle Flüge liegt das Verhältnis bei 0,95 (M30T) und 1,04 (M4T), je Flug aber auch einmal 15 bis 20 % daneben.

**Schnelle Flüge gegen den Wind sind selten:** In allen 41 Flügen gibt es nur eine Handvoll Abschnitte über 12 m/s Luftgeschwindigkeit, einen davon gegen starken Wind.

**Eigenheiten der UAV-BOS-Daten [M]:**
- `height_m` ist die Höhe über dem Startpunkt, `elevation_m` die über dem Ellipsoid (rund 43 m mehr).
- `recorded_at` ist die Empfangszeit. Alte Werte kommen nach Funklücken gebündelt nach.
- Es gibt Lücken bis zu 3 Minuten.
- UAV-BOS liefert auch Einzelakkus (Seriennummer, Spannung, Temperatur, Zyklen), Wind, Geschwindigkeit und DJIs Rückflugbedarf [Q1], **auch rückwirkend**. In allen 41 eigenen Flügen sind sie vorhanden:
  - **DJIs Rückflugbedarf** (ohne Landereserve) beim Vergleichsflug: genau so viel, wie wirklich verbraucht wurde. Bei kurzen Heimwegen rechnet DJI 5 bis 10 Punkte zu viel.
  - **Akkupaare** liegen in der Luft höchstens 3 Punkte auseinander.
  - **Gemessener Wind** (36 Flüge): im Mittel 0,8 m/s schwächer als die Vorhersage in 80 m, einzelne Flüge 4,6 m/s schwächer bis 2,3 m/s stärker. Die Richtung ist nur auf 45° genau.
  - **Akkutemperatur** in der Luft: 14 bis 43 °C, meist um 30 °C.
  - **Restflugzeit** fehlt in der Luft nur in den ersten 18 Sekunden nach dem Start. Sonst heißt „fehlt“: Motoren aus.

## 2. Verbrauch und Wind

- Eine Drohne verbraucht bei rund 9 m/s Luftgeschwindigkeit etwas weniger als im Schweben, danach steigt der Verbrauch steil. Für die M4 ergeben DJIs Angaben 0,86 bei 9 m/s und 1,01 bei 14 m/s [Q2]. Simulationen für andere Multikopter kommen auf 0,91 und 1,09 am jeweils günstigsten Punkt [Q3].
- Für M30T, M4T und M300 gibt es **keine veröffentlichten Messwerte** bei 15 bis 23 m/s Luftgeschwindigkeit, also genau im kritischen Rückweg.
- `Vr = 14 m/s` ist für die M4 DJIs eigener Testwert [Q2]. Für die M30T gibt es keinen veröffentlichten Wert. Die eigene Abschätzung aus Messungen an anderen Drohnen ergibt 14 bis 20 m/s, Mitte 16,5 [R]. 14 ist das vorsichtige Ende davon und passt zum Vergleichsflug. Dieser Flug ist deshalb kein unabhängiger Beweis.
- Schweben im Wind kostet eher weniger als bei Windstille. Niedriger Verbrauch bedeutet also nicht wenig Wind.
- Auf dem Hinweg mit Rückenwind lässt sich der Wind aus dem Verbrauch nicht erkennen [R].

## 3. Windvorhersage

- Auch eine nur eine Stunde alte Vorhersage liegt in rund 100 m Höhe über der Nordsee um etwa 1,9 m/s daneben (Vorgängermodell gegen Messmasten) [Q4]. Daraus folgt der Zuschlag: 1,645 × 2,0 = 3,3 m/s deckt rechnerisch rund 95 % ab, wenn die Fehler normalverteilt sind. Große Fehler sind häufiger, und bei stabiler Luft über See im Frühjahr und Sommer wären eher 4,1 m/s nötig. Für ICON-D2 in dieser Höhe gibt es keine veröffentlichte Prüfung.
- Die Streuung der Ensemble-Vorhersage ist in den ersten Stunden viel zu klein und taugt nicht als Sicherheit [Q4].
- Böen gibt es nur für 10 m Höhe [Q5]. Der Böenwert ist über See oft kleiner als der mittlere Wind in 100 m.
- Beim Vergleichsflug nennt das Vorhersagearchiv 7,6 m/s in 80 m Höhe. Die Drohne selbst hat 7,2 m/s gemessen (Median), auf dem Rückweg bis 9,4 m/s.
- Wind laut DJI Pilot: Bei M30 und M4 wird die Richtung relativ zur Drohne angezeigt. Abgelesen wird deshalb nur die Stärke.

## 4. Akkus

| | M30T (TB30) | M300 (TB60) | M4T |
|---|---|---|---|
| Energie | 2 × 131,6 Wh | 2 × 274 Wh | 99,5 Wh |
| Zyklen laut DJI | 400 [Q6] | 200 [Q7] | 200 [Q2] |
| Heizt selbst | ja, bis zum Start | ja | nein |

- Die Prozentanzeige bezieht sich sehr wahrscheinlich auf die gelernte Kapazität. Alterung steckt also schon darin: 1 % eines alten Akkus enthält weniger Energie. Sie darf nicht noch einmal abgezogen werden.
- Unter 40 % enthält 1 % etwas weniger Energie als darüber (Auswertung offener M350-Flüge [Q8]).
- Für TB30, TB60 und den M4-Akku gibt es keine veröffentlichte Alterungskurve.
- Allein aus Prozentwerten ist der Verbrauchsfaktor eines Akkus nach 10 Flügen auf rund ±2,5 % bekannt, eine Lebensdauer daraus aber noch lange nicht [R].

## 5. Grenzen der Technik

- **M210, 2020:** Nach dem Ausfall eines Akkus fiel die Anzeige von 97 auf 48 %. Die Drohne begrenzte ihre Neigung auf rund 15° statt 25° und kam gegen den Wind nicht mehr heim, auch nicht im Sportmodus [Q9]. Für M30T, M300 und M4T ist dazu nichts bekannt.
- **DJI-Windgrenze:** 12 m/s laut Datenblatt, bei der M4T ausdrücklich nur für Start und Landung. Über die Rückkehr schreibt DJI, dass die Drohne bei zu starkem Wind eventuell nicht heimkommt.
- **Reserve:** Die Empfehlungen für Drohnen im Bevölkerungsschutz nennen als Muster eine Warnung bei 30 % und eine Rückkehrwarnung bei 20 % [Q10].

## 6. Verworfene Verfahren

| Verfahren | Grund |
|---|---|
| Verbrauch der letzten Minuten hochrechnen | Unterschätzt den Rückweg gegen den Wind im Mittel um rund 30 %, im ungünstigen Fall um 50 % [R] |
| Wind und Kurve im Flug mitschätzen (Kalman-Filter) | Ausprobiert. Der erwartete Rückweg wurde dadurch um rund 10 % zu kurz. Der Alarm kam später |
| Maschinelles Lernen | Viel zu wenige schnelle Flüge |
| Wind aus der Bewegung der Drohne | Ausprobiert, in mehreren Abschnitten sogar falsches Vorzeichen |
| DJIs Restflugzeit als Zeit für den Rückweg | Bei der Umkehr mehr als doppelt so hoch wie die Wirklichkeit |

## Quellen

1. DJI Cloud API, Eigenschaften der Matrice-4-Serie: <https://developer.dji.com/doc/cloud-api-tutorial/en/api-reference/pilot-to-cloud/mqtt/m4-series/properties.html>
2. DJI Matrice 4, technische Daten: <https://enterprise.dji.com/matrice-4-series/specs>
3. Bauersfeld, Scaramuzza: Range, Endurance, and Optimal Speed Estimates for Multicopters: <https://arxiv.org/pdf/2109.04741>
4. Heppelmann u. a. 2017, Windvorhersage in Nabenhöhe, Vergleich mit FINO1 bis 3: <https://www.schweizerbart.de/content/papers/download/87335>
5. Open-Meteo, DWD-ICON-Schnittstelle: <https://open-meteo.com/en/docs/dwd-api>, Bedingungen: <https://open-meteo.com/en/terms>
6. DJI TB30, Sicherheitshinweise: <https://dl.djicdn.com/downloads/matrice-30-series/20230918/Matrice30_Series_Intelligent_Flight_Battery_Safety_Guidelines_v2.0.pdf>
7. DJI M300 RTK, Wartungshandbuch: <https://dl.djicdn.com/downloads/matrice-300/20250108/M300_RTK_Maintenance_Manual_v1.8_EN.pdf>
8. Offene Flugaufzeichnungen einer M350: <https://github.com/iSensUIUC/dji-flight-log>
9. AAIB, Unfalluntersuchung DJI M210: <https://assets.publishing.service.gov.uk/media/623c504ee90e0779a18d3fc0/DJI_Matrice_M210_V1_n-a_05-22.pdf>
10. BBK, Empfehlungen für gemeinsame Regelungen zum Einsatz von Drohnen im Bevölkerungsschutz: <https://www.bbk.bund.de/SharedDocs/Downloads/DE/Mediathek/Publikationen/Krisenmanagement/drohnen-empfehlungen.pdf>

Im Text steht [Q1] für Quelle 1 und so weiter.
