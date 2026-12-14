# Randnotiz

Handschriftliche Notizen für **Windows 11 und den Surface Pen**: Notizbücher, PDFs und Bilder
beschriften, Seiten verwalten, als PDF exportieren. Aktuelle Version **0.22.0**.

![Übersicht](docs/bilder/uebersicht.png)

![Notiz mit Papiermuster, Objekten und Seitenleiste](docs/bilder/editor.png)

> **Agentic Coding:** Der Code dieses Projekts wurde vollständig von **Claude Code** geschrieben.
> Anforderungen, Entscheidungen, Hardware-Tests und Abnahme kommen von Jens Eidecker.
> Details unten unter [Wer hat was gemacht](#wer-hat-was-gemacht).

## Funktionen

- **Vier Schreibwerkzeuge mit Stiftdruck:** Stift, Bleistift, Füller (schräge Feder), Textmarker; dazu Radierer
- **Werkzeugrad** per langem Stiftdruck statt fester Werkzeugleiste, Rückgängig und Wiederholen
- **Lasso:** Handschrift auswählen, verschieben, kopieren
- **Lineal** mit Skala und Einrasten, **Formerkennung** macht gezeichnete Formen sauber
- **Whiteboard Mode:** bildschirmfüllend schreiben
- **PDFs und Bilder importieren** (PDF, PNG, JPEG, BMP, GIF, WebP) und beschriften; Bilder drehen und zuschneiden
- **Papier je Seite:** ohne Muster, liniert, kariert, gepunktet; Seiten umsortieren und duplizieren
- **Notizbücher**, Suche über Notiztitel, Verschieben per Ziehen
- **PDF-Export**: Handschrift als Vektor, PDF-Text bleibt auswählbar
- **Papierkorb** für Notizen und Seiten, **Sicherung und Wiederherstellung**
- Fluent-Design von Windows 11, helles und dunkles Design

<p>
  <img src="docs/bilder/whiteboard-rad.png" alt="Werkzeugrad im Whiteboard Mode" width="49%">
  <img src="docs/bilder/lineal-45.png" alt="Lineal" width="49%">
</p>

## Technik

| Baustein | Wofür |
|---|---|
| **C# / WPF auf .NET 10** | Oberfläche und Stifteingabe (WPF liefert Stiftdruck je Punkt und einen eigenen Stift-Thread) |
| **PDFium** | PDFs anzeigen, Seiten übernehmen, Striche als Vektor einbetten |
| **SkiaSharp** | Grafik und Bildverarbeitung |
| **NSIS** | Installer ohne Administratorrechte, x64 und ARM64 |

WinUI 3 wurde geprüft und verworfen: Ink-Steuerelemente gibt es dort Stand Dezember 2026 nur in
Experimental-Ausgaben des Windows App SDK.

```
src/Randnotiz.Core     Notizen, Speicherung, Rückgängig, Radierer, Import, Export (läuft auch unter Linux)
src/Randnotiz.App      Windows-Oberfläche und Stifteingabe
tests/Randnotiz.Core.Tests    über 340 automatische Tests für den Kern
tests/Randnotiz.App.SelfTest  bedient die echte Oberfläche einmal komplett durch
installer/             Installer-Skript (NSIS)
```

## Bauen

Benötigt das **.NET 10 SDK von Microsoft** (Version laut `global.json`).

```bash
git clone https://github.com/blaerf/Randnotiz.git
cd Randnotiz
dotnet test tests/Randnotiz.Core.Tests     # Kern-Tests, laufen auch unter Linux
dotnet run --project src/Randnotiz.App     # App starten (Windows)
./build-installer.sh                        # Installer bauen (braucht makensis)
```

Die Notizen liegen unter `%LOCALAPPDATA%\Randnotiz\Notes`, ein Ordner je Notiz.

## Wer hat was gemacht

**Claude Code (Anthropic)** hat den gesamten Code geschrieben, einschließlich Tests, Installer und
Build-Pipeline. Alle Commits in diesem Repository stammen von Claude.

**Jens Eidecker ([@blaerf](https://github.com/blaerf))** ist Auftraggeber und Product Owner:

- legt Funktionen und Verhalten fest und trifft die fachlichen und gestalterischen Entscheidungen
  (z. B. Lasso-Regeln, Bedienelemente in 48 px für Stift und Finger, Fluent-Design)
- testet jede Version auf echter Hardware (Surface Pro 9 mit Surface Slim Pen 2), darunter eine
  Gesamtprüfung von Version 0.14.0 mit 271 Prüfschritten
- gibt Versionen frei oder schickt sie mit konkreten Befunden zurück

Entstanden ist die App in zehn Tagen (2.–12. Dezember 2026) über 25 Versionen.

## Über dieses Repository

Entwickelt wird auf einer selbst gehosteten Forgejo-Instanz mit eigener Prüf- und
Release-Pipeline (Tests, Builds für x64 und ARM64, Installer). Dieses GitHub-Repository ist ein
automatisch aktualisierter Spiegel des Codes; Prüfprotokolle und Entwicklungsdokumentation
bleiben im internen Repository.
