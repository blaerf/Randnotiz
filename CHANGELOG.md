# Changelog

Jede Version hat einen Abschnitt. Die Pipeline übernimmt ihn als Text des Releases.

## 0.22.0

- „Ordner“ heißen jetzt „Notizbücher“, mit neuem Buchsymbol in der Leiste, auf den Karten in der Übersicht und im Menü „Notizbuch …“
- Die linke Leiste zeigt rechts neben jedem Notizbuch, wie viele Notizen direkt darin liegen
- Dateiformat unverändert; Ordner beim Export und im Dateisystem heißen weiter „Ordner“

## 0.21.1

- Aussehen gegen die offizielle Microsoft-Dokumentation und die WinUI-3-Standardstile geprüft und angeglichen
- Knöpfe sehen nicht mehr aus wie Eingabefelder: feiner WinUI-Rand statt kräftiger Unterkante; nur Eingabefelder haben die Unterkante
- Gewähltes Werkzeug, Kacheln/Liste und die Wahl in den Einstellungen sind blau gefüllt wie Umschaltknöpfe in Windows
- Navigation: gewählter Eintrag zart hinterlegt mit blauem Strich, normale Schrift
- Dialoge wie in Windows: bestätigender Knopf links, „Abbrechen“ rechts, gleich breit, höchstens 548 px breit
- Schalter, Schieberegler, Bildlaufleisten, Menüs, Hinweisleisten und QuickInfos in den WinUI-Maßen; Farben exakt nach WinUI
- Schriftgrößen nach der Typskala von Windows (Titel 28, Untertitel 20); Symbole 16 bzw. 20 px
- Bedienung, Knopfgröße (48 px) und Dateiformat unverändert

## 0.21.0

- Neues Aussehen im Fluent-Design von Windows 11 (nach dem Mockup in docs/design): ruhigere Flächen, feine Ränder, 4 px und 8 px Ecken, Schrift Segoe UI Variable
- Helles und dunkles Design: anfangs wie Windows, umschaltbar in Einstellungen › Bedienung › Design (Hell, Dunkel, Wie Windows). Das Blatt bleibt immer weiß
- Akzentfarbe Windows-Blau statt Grün, auch bei Lineal, Griffen und Lasso-Rahmen
- Knöpfe 48 px hoch statt 56, weiter gut mit Finger und Stift zu treffen
- Übersicht: Titel, Suche und Darstellung in einer Zeile; Notizkarten mit Vorschau oben; Unterordner als Karten; Hinweise als Infoleiste
- Gewähltes Werkzeug mit zarter Akzentfläche und Strich darunter, Navigation mit Strich links; Dialoge mit abgesetzter Knopfzeile
- Werkzeugleiste und Werkzeugrad sind beide umgestellt. Bedienung und Dateiformat der Notizen unverändert

## 0.20.0

- Neu zum Ausprobieren: Werkzeugrad statt Werkzeugleiste. Einstellungen › Bedienung › „Werkzeugrad“. Ab der nächsten geöffneten Notiz gibt es keine Werkzeugzeile mehr; Werkzeuge, Farben und Stärken stecken im Rad
- Das Rad öffnet der Werkzeugknopf unten rechts (zeigt Werkzeug und Farbe), ein langer Druck mit der Stiftspitze oder ein Rechtsklick. In der normalen Ansicht hat es acht Werkzeuge, dazu „Bewegen“ und „Objekte“
- Titelzeile, Hinweisleisten für Auswählen und Objekte sowie der Whiteboard Mode bleiben, wie sie sind
- Wiederholen: holt zurückgenommene Schritte wieder (Leiste, Werkzeugblock, Rad, Strg+Y oder Strg+Umschalt+Z)
- Rückgängig und Wiederholen stehen jetzt auch im Werkzeugrad, im Whiteboard Mode also ohne Tastatur
- In der Werkzeugleiste sind Rückgängig und Wiederholen Symbolknöpfe
- Startwert bleibt die Werkzeugleiste; Dateiformat der Notizen unverändert

## 0.19.0

- Ziehen sieht aus wie gewohnt: Nach kurzem Halten wird der Eintrag zur Miniatur, die am Stift oder Finger hängt. Das Original bleibt blass an seinem Platz
- Mehrere gewählte Notizen erscheinen als kleiner Stapel mit ihrer Zahl
- Seitenleiste und Reihenfolge beim PDF-Export: Die anderen Einträge machen Platz, statt dass eine Linie die Einfügestelle zeigt
- Beim Ablegen schrumpft die Miniatur in den Ordner oder gleitet an ihren Platz; ohne Ziel fliegt sie zurück
- Bedienung und Dateiformat unverändert

## 0.18.0

- Verschieben per Ziehen: Eintrag kurz halten (Stift, Finger oder Maus), dann ziehen und loslassen. Ohne Halten tippt und rollt alles wie bisher
- Übersicht: Notizen auf einen Ordner in der Leiste, einen Unterordner-Knopf oder auf „Alle Notizen“ (ohne Ordner) ziehen. Im Auswahlmodus kommen alle gewählten Notizen mit
- Ordner auf einen anderen Ordner ziehen (wird Unterordner, Inhalt kommt mit) oder auf „Alle Notizen“ (oberste Ebene). Nicht in sich selbst oder einen Unterordner
- Seiten in der Seitenleiste an eine neue Stelle ziehen; die Seite wird angezeigt, Rückgängig stellt sie zurück
- Reihenfolge beim gemeinsamen PDF-Export ebenfalls per Ziehen
- Ein grüner Rahmen zeigt den Zielordner, eine grüne Linie die Einfügestelle; am Listenrand rollt die Liste mit. Loslassen ohne Ziel ändert nichts
- Entfallen: „In Ordner verschieben“ und „Verschieben“ mit dem Ordnerdialog, die Knöpfe Anfang/Hoch/Runter/Ende in der Seitenleiste und im Reihenfolge-Dialog. Duplizieren und Papierkorb bleiben Knöpfe
- Dateiformat unverändert

## 0.17.0

- Formerkennung: Form zeichnen und den Stift am Ende kurz ruhig halten, dann wird daraus eine saubere Form. Wer gleich abhebt, behält den Strich, wie er ist
- Erkannt werden gerade Linien, Dreiecke, Rechtecke, Quadrate, andere Vierecke (Raute, Parallelogramm, schief), Kreise und Ellipsen. Fast waagrechte oder senkrechte Linien, Rechtecke und Ellipsen werden ausgerichtet
- Gilt für Stift, Bleistift, Füller und Textmarker; die Form behält Werkzeug, Farbe und Stärke. Am Lineal wird nichts umgewandelt
- Rückgängig bringt zuerst den freihändigen Strich zurück
- Ein- und ausschalten über „…“ (Ansicht) › Formen erkennen, im Whiteboard Mode über die Mitte des Werkzeugrads. Anfangs an; der Zustand wird gemerkt
- Die Formen sind normale Striche (radieren, Lasso, PDF). Dateiformat unverändert

## 0.16.0

- Digitales Lineal: halbdurchsichtig über der Seite, ein- und ausblenden über „…“ (Ansicht) › Lineal, im Whiteboard Mode über die Mitte des Werkzeugrads (Schalter im Feld daneben)
- Verschieben am mittleren Griff, stufenlos drehen an den Griffen nahe den Enden; Winkelanzeige; rastet alle 15° ein, Weiterdrehen löst, jeder Winkel erreichbar
- Auf dem Lineal oder dicht an einer Kante aufsetzen: gerade Linie genau entlang der Kante, so lang wie gezogen, mit Stift, Bleistift, Füller oder Textmarker und allen ihren Einstellungen
- Skala in Millimetern und Zentimetern der Seite; sie wächst mit dem Zoom. 5 cm an der Skala sind im PDF 50 mm
- Griffe schreiben nicht; langes Halten auf einem Griff öffnet im Whiteboard Mode kein Rad. Radierer, Stiftende und Lasso arbeiten wie bisher
- Das Lineal ist nur ein Hilfsmittel: nicht gespeichert, nicht in Vorschau, Sicherung oder PDF. Die Linien sind normale Striche (rückgängig, radieren, Lasso)
- Werkzeugrad: Die Mitte öffnet ihr Feld jetzt auch bei Radierer und Auswählen (dann nur mit dem Linealschalter)
- Dateiformat unverändert

## 0.15.0

Behebungen und Wünsche aus der Gesamtprüfung von 0.14.0 auf dem Surface:

- Esc schließt das Werkzeugrad im Whiteboard Mode wieder (der Tastendruck kam dort nicht an)
- Bildschirmtastatur: Ein Tipp mit Finger oder Stift in ein Textfeld (Suche, Namen, Titel) öffnet die Tastatur von Windows. Die eigene Tastatur der App und ihre Knöpfe sind entfallen; dadurch erscheinen nie mehr zwei Tastaturen
- Durchsichtige Bilder sind jetzt durchsichtig statt auf Weiß gelegt: Papiermuster und alles darunter scheint durch, auf dem Blatt, in den Vorschaubildern und im PDF
- Lasso: Ein Strich zählt auch dann als umschlossen, wenn er bis zu seiner eigenen Breite über die Lasso-Linie ragt, für alle vier Werkzeuge
- Einfügen: Ist die Kopie größer als die Seite, wird sie passend verkleinert eingefügt statt abgelehnt
- Übersicht: Im Auswahlmodus gibt es „In den Papierkorb“ für alle ausgewählten Notizen auf einmal
- Papier auf importierten Seiten: Hinweis gekürzt
- Dateiformat unverändert

## 0.14.0

- Eingefügte Bilder drehen: Im Objektwerkzeug hat ein gewähltes Bild über seiner oberen Kante einen runden Drehgriff. Jeder Winkel ist möglich, der aktuelle Winkel steht beim Drehen daneben
- Einrasten bei 0°, 90°, 180° und 270° (5° Bereich). Weiterdrehen löst es; so ist auch ein Winkel dicht daneben erreichbar
- Bilder zuschneiden: „Zuschneiden“ in der Objektleiste zeigt das ganze Bild mit großen Griffen an Ecken und Kanten. „Übernehmen“, „Abbrechen“, „Ganzes Bild“
- Ausgeblendete Teile bleiben erhalten und lassen sich jederzeit wieder einblenden; die Bilddatei wird nie verändert. Kopien sind unabhängig
- Handschrift und andere Objekte bleiben beim Drehen und Zuschneiden, wo sie sind. Jeder Dreh- und Zuschneidevorgang ist ein Rückgängig-Schritt
- Ein gedrehtes Bild darf über den Blattrand ragen; der Rand schneidet es auf dem Blatt und im PDF ab, verschoben oder verkleinert wird nichts
- PDF-Export zeigt Drehung und Ausschnitt; ausgeblendete Bildteile stehen nicht in der PDF
- Dateiformat: Notizen mit gedrehten oder zugeschnittenen Bildern haben Dateiversion 4, Sicherungen davon Version 5. Ältere Versionen lehnen sie mit Meldung ab, statt Drehung oder Ausschnitt still zu verlieren. Alle übrigen Notizen bleiben unverändert

## 0.13.4

- Werkzeugrad mit Hover-Effekt: Was unter der schwebenden Stiftspitze (oder der Maus) liegt, wird hervorgehoben – Werkzeug, Farbe, Stärke, Mitte, Bogen und X. Gesperrte Teile leuchten nicht auf
- Sonst wie 0.13.3; Dateiformat unverändert

## 0.13.3

- Werkzeugrad: Symbol und Name stehen in allen sechs Feldern mittig (vorher in vier Feldern zur Mitte hin versetzt)
- Dafür ist der Werkzeugring etwas breiter und das Rad etwas größer (Durchmesser rund 3 % mehr); Farben und Stärken bleiben gleich groß
- Sonst wie 0.13.2; Dateiformat unverändert

## 0.13.2

- Werkzeugrad: Alle Beschriftungen bleiben mit Abstand in ihrem Feld; sie gehen nicht mehr bis an den Rand oder darüber hinaus. Passt ein Text nicht ganz, wird er etwas kleiner gesetzt
- Radierer jetzt links, „Auswählen“ unten links (dort ist Platz für den längeren Namen)
- Stärkenstufen nur noch mit der Zahl beschriftet, „mm“ steht in der Mitte
- Mitte kürzer: Werkzeug, Stärke, Farbe (mit Deckkraft, wenn unter 100 %), „ohne Druck“ nur wenn der Stiftdruck aus ist
- Sonst wie 0.13.1; Dateiformat unverändert

## 0.13.1

- Werkzeugrad im Whiteboard Mode lässt sich leichter öffnen: Das Rutschen der Spitze beim Aufsetzen und leichtes Zittern beim Halten zählen nicht mehr als Strich
- Ein kurzer Strich mit anschließender Denkpause bei aufgesetztem Stift öffnet das Rad nicht mehr
- Werte nach einer Messung auf dem Surface: 0,6 s halten, höchstens etwa 2 mm vom Aufsetzpunkt, danach höchstens etwa 1,5 mm Zittern
- Sonst wie 0.13.0; Dateiformat unverändert

## 0.13.0

- Whiteboard Mode ohne dauerhafte Leiste: Die Zeichenfläche bleibt frei. Werkzeuge und Einstellungen stecken in einem runden Werkzeugrad
- Rad öffnen: mit der Stiftspitze 0,6 Sekunden still auf das Blatt (oder daneben) drücken. Es erscheint an dieser Stelle; nahe am Rand rückt es so weit nach innen, dass alles erreichbar ist
- Im Rad: Stift, Bleistift, Füller, Textmarker, Radierer und Auswählen (Lasso zum Auswählen und Verschieben). Ein Werkzeug antippen wählt es und schließt das Rad
- Außen links die neun Farben, rechts fünf Stärken je Werkzeug; der grüne Bogen um die Mitte stellt die Stärke stufenlos ein. Das Rad bleibt dabei offen
- Die Mitte zeigt Werkzeug, Stärke, Farbe und Deckkraft. Antippen klappt daneben Deckkraft und Stiftdruck auf
- Neben das Rad tippen übernimmt alles und schließt es, ohne zu schreiben; der nächste Strich hat die neuen Werte
- Das X oben im Rad führt wie bisher zur normalen Ansicht derselben Seite
- Ein normaler Strich beginnt wie bisher sofort; nur ein still gehaltener Stift öffnet das Rad und hinterlässt dabei keinen Punkt. Stiftende radiert weiter, Finger öffnen das Rad nicht
- Die frühere Leiste mit Lasche und Andocken entfällt. Ihre gemerkte Lage (`whiteboard.json`) bleibt unangetastet liegen und wird nicht mehr benutzt
- Dateiformat unverändert: Mit 0.13.0 bearbeitete Notizen öffnet auch 0.12.0

## 0.12.0

- Neuer Papierkorb: ganze Notizen und einzelne Seiten löschen und wiederherstellen. Nichts wird automatisch gelöscht
- Seite löschen: in der Seitenleiste unten „In den Papierkorb“. Auch die letzte Seite; die Notiz bleibt dann mit einer neuen leeren Seite
- Notiz löschen: in der Übersicht am Eintrag „…“ und „In den Papierkorb“
- „Papierkorb“ links in der Leiste zeigt jeden Eintrag mit Vorschau, Art (ganze Notiz oder einzelne Seite), Löschzeitpunkt und Herkunft
- Wiederherstellen legt Notizen in ihren Ordner zurück (fehlt er, unter „Alle Notizen“ mit Hinweis) und Seiten an ihre alte Stelle (fehlt die Notiz, als neue Notiz)
- Einzelne Einträge endgültig löschen und „Papierkorb leeren“, jeweils mit Rückfrage
- Der Papierkorb kommt mit in die Sicherung und beim Einlesen wieder in den Papierkorb, ohne doppelte Einträge
- Sicherungen mit Papierkorbeinträgen lassen sich erst ab 0.12.0 einlesen; ältere Versionen lehnen sie ab, ohne etwas zu ändern. Sicherungen ohne Einträge bleiben wie bisher

## 0.11.0

- Neuer „Whiteboard Mode“: In der geöffneten Notiz oben „Whiteboard Mode“ antippen. Die aktuelle Seite füllt den ganzen Bildschirm, statt der Leisten gibt es nur eine kleine schwebende Leiste
- Die Leiste hat Stift, Bleistift, Füller und Textmarker mit ihren gewohnten Einstellungen (Pfeil neben jedem Werkzeug) und ein X, das zur normalen Ansicht derselben Seite zurückführt
- Lasche antippen klappt die Werkzeuge ein und aus; Lasche ziehen verschiebt die Leiste frei über den Bildschirm
- In Randnähe dockt sie an: oben und unten waagerecht, links und rechts senkrecht. Erneutes Ziehen löst sie wieder
- Lage, Andockseite und Klappzustand merkt sich das Gerät, auch nach einem Neustart; die App startet weiterhin in der normalen Ansicht
- Seite, Handschrift, Bilder, PDF-Inhalte und Papiermuster bleiben unverändert; Leiste und Menüs kommen nicht in PDF oder Sicherung
- Dateiformat unverändert: Mit 0.11.0 bearbeitete Notizen öffnet auch 0.10.0

## 0.10.0

- Seiten umsortieren: Seite in der Seitenleiste antippen, dann unten „Anfang“, „Hoch“, „Runter“ oder „Ende“
- „Duplizieren“ legt direkt hinter der Seite eine vollständige Kopie an (Handschrift, Bilder, PDF-Inhalte, Papier, Seitengröße) und öffnet sie
- Original und Kopie lassen sich unabhängig bearbeiten; die Handschrift bleibt Handschrift
- Jeder Knopfdruck lässt sich einzeln rückgängig machen; Rückgängig beim Duplizieren entfernt nur die Kopie
- Auf der ersten bzw. letzten Seite sind die sinnlosen Knöpfe gesperrt
- Dateiformat unverändert: Mit 0.10.0 bearbeitete Notizen öffnet auch 0.9.0

## 0.9.0

- Neues Werkzeug „Auswählen“: mit dem Stift ein Lasso um Handschrift ziehen; ausgewählt wird, was ganz darin liegt (alle vier Schreibwerkzeuge)
- Ein Rahmen zeigt die Auswahl; im Rahmen ziehen verschiebt sie, am Seitenrand hält sie an
- „Kopieren“ und „Einfügen“: auf derselben Seite, auf anderen Seiten und in anderen Notizen; die Kopie erscheint ausgewählt in der Mitte des sichtbaren Bereichs
- Ist die Kopie größer als die Zielseite (kleine PDF-Seite), wird nichts eingefügt und ein Hinweis erscheint
- Verschieben und Einfügen lassen sich als Ganzes rückgängig machen
- Bilder, PDF-Seiten und Papiermuster werden nie ausgewählt
- Das Menü „Einfügen“ (Leere Seite, PDF oder Bild) steht jetzt oben in der Titelzeile neben „Papier“
- Dateiformat unverändert: Mit 0.9.0 bearbeitete Notizen öffnet auch 0.8.0

## 0.8.0

- Papier für jede Seite: ohne Muster, liniert, kariert oder gepunktet (Knopf „Papier“ oben rechts)
- Zeilenabstand, Kästchengröße und Punktabstand von 2 bis 20 mm in 0,5-mm-Schritten; Start 8 mm bzw. 5 mm
- Neue leere Seiten übernehmen Muster und Abstand der angezeigten Seite
- Das Muster liegt unter Schrift, Bildern und PDF-Seiten; importierte Notizseiten haben kein Muster
- PDF-Export wahlweise mit oder ohne Papiermuster, auch aus der Übersicht
- Die Einstellungen zeigen die Version der laufenden App
- Notizen und Sicherungen mit Papiermuster lassen sich in 0.7.1 nicht öffnen (verständliche Meldung, nichts geht verloren)

## 0.7.1

- Textmarker gleicher Farbe und Deckkraft werden nicht mehr dunkler, wo sie sich überlappen, auch nicht nach dem Radieren. Das gilt auf dem Blatt, in der Vorschau und im PDF.

## 0.7.0

- Neue Schreibwerkzeuge: Bleistift, Füller (Schrägfeder) und Textmarker, jeweils mit eigenem Knopf
- Für jedes Werkzeug Farbe, Strichstärke, Deckkraft und Stiftdruck einstellbar; die Werte bleiben je Werkzeug erhalten, auch nach dem Neustart
- Textmarker liegt immer unter der Schrift
- Menüs schließen nach einer Auswahl von selbst; die nächste Berührung des Blatts schreibt sofort mit den neuen Werten
- Ist ein Menü offen, schließt das Antippen des Blatts es, ohne einen Strich zu machen
- „Exportieren“ und „Ansicht“ stehen jetzt rechts in der Titelzeile
- Notizen mit den neuen Werkzeugen lassen sich in 0.6.1 nicht mehr öffnen (verständliche Meldung, nichts geht verloren)

## 0.6.1

- Angetippte Knöpfe, Werkzeuge, Seiten und Notizen bekommen keinen roten Rahmen mehr
- Mit der Tastatur zeigt ein dunkler Rahmen, wo man gerade ist
- Gewählte Seiten und Farben bleiben grün umrandet, auch wenn sie gerade bedient werden

## 0.6.0

- Notizen in der Übersicht auswählen und als PDF exportieren
- Wahlweise eine gemeinsame PDF mit eigener Reihenfolge oder eine PDF je Notiz

## 0.5.1

- Beim Wiederherstellen fragt die App nur noch bei Notizen, die abweichen. Gleiche werden übersprungen.
