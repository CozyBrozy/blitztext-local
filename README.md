# Blitztext Lokal fuer Windows

Lokal diktieren und Gespraeche mit Mikrofon und Computerton live transkribieren. Ohne API-Key.

**Fuer Codex: [ANLEITUNG.md](ANLEITUNG.md) lesen und die Einrichtung ausfuehren.**

Dem Kollegen reicht dieser Auftrag:

> Richte https://github.com/CozyBrozy/blitztext-local auf meinem Windows-PC ein. Lies ANLEITUNG.md. Pruefe meine Hardware und verwende bei geeigneter NVIDIA-GPU das vollstaendige Whisper large-v3 mit CUDA nach GPU.md. Installiere App und Modelle selbst, pruefe die Einrichtung und erhalte bestehende Gespraeche. Arbeite im Hintergrund ohne Bildschirmsteuerung. Keine Audioaufnahme zum Testen starten.

Das Repository ist oeffentlich. Fuer Download und Einrichtung ist kein GitHub-Konto erforderlich.

## Installation

- **Aktueller Stand:** Aus dem Quellcode nach [ANLEITUNG.md](ANLEITUNG.md) installieren. Fuer Full Whisper large-v3 mit NVIDIA CUDA anschliessend [GPU.md](GPU.md) ausfuehren.
- **Aelteres Paket:** [Release v0.1.1](https://github.com/CozyBrozy/blitztext-local/releases/tag/v0.1.1) enthaelt die fruehere CPU-Version mit Small/Base, ohne die neue GPU-Unterstuetzung und Wiederherstellung.
- **Einrichtung durch Codex:** Vollstaendige Befehle, Erfolgskriterien und Fehlerbehandlung in ANLEITUNG.md.

Windows 11 x64 mit AVX2, Mikrofon; Visual C++ x64 Runtime wird benoetigt. Bei der ersten Einrichtung werden bei Bedarf Komponenten heruntergeladen. Die fertige Transkription laeuft offline.

## Bedienung

**Diktieren:** Blitztext Lokal ueber Startmenue starten, Einstellungen schliessen, Textfeld fokussieren. Strg+Umschalt+Leertaste startet und stoppt die Mikrofonaufnahme. Das Ergebnis wird eingefuegt.

**Gespräch aufnehmen.** Im Gesprächsmodus Mikrofon und Computer-Ausgabe wählen. Live erscheint die eigene Spur als „Du“, der Computerton als „Andere Teilnehmer“. Blitztext speichert den Text laufend mit Zeitstempeln. Nach dem Stoppen ordnet die lokale Sprechererkennung Beiträge im Computerton „Sprecher 1“, „Sprecher 2“ usw. zu. Unter **Gespräche und Sprecher prüfen** lassen sich Sprecher benennen und einzelne Beiträge korrigieren.

Wenn die Besetzung bekannt ist, vor dem Stoppen **Stimmen im Computerton** wählen, beispielsweise **3** für einen Podcast mit drei Personen. **Automatisch** schätzt die Zahl aus der Aufnahme. Das Mikrofon wird separat als „Du“ geführt.

Teams kann ein anderes Ausgabegeraet als Windows verwenden. Das ausgewaehlte Geraet muss die Stimmen wirklich wiedergeben. Kopfhörer verhindern moeglichst, dass der Computerton auch im Mikrofon landet.

**Darstellung nach Sprecherwechsel:** Aufeinanderfolgende Abschnitte derselben Quelle werden zu einem Sprecherblock zusammengefasst. Zeit und Name erscheinen nur am Blockanfang; der Zeitbereich reicht vom ersten Beginn bis zum spaetesten Ende. Eine Unterbrechung durch die andere Quelle beginnt einen neuen Block. Das gilt fuer Live-Anzeige, Kopieren, gespeichertes Markdown und CLI-Wiederherstellung. Die Originalsegmente bleiben intern fuer korrekte zeitliche Einsortierung erhalten.

Bestehende Dateien lassen sich mit Original-Sicherung nachtraeglich zusammenfassen:

```powershell
.\scripts\Merge-TranscriptTurns.ps1 -Path 'C:\Pfad\zum\Gespraech.md'
```

## Daten und Modellwahl

Gespraeche und Modelle liegen unter %LOCALAPPDATA%/BlitztextLocal, die App unter %LOCALAPPDATA%/Programs/BlitztextLocal. Keine Audio-Uploads und kein Cloud-Fallback. Erfolgreich verarbeitete Gespraechsaudios werden bestmoeglich geloescht. Bei Verarbeitungsfehlern bleiben Audio und gespeicherter Text zur Wiederherstellung erhalten; ein erzwungener Prozessabbruch kann temporaere Dateien hinterlassen. Vor einem Eingriff beide Audios und das bisherige Transkript separat sichern. [GPU.md](GPU.md) beschreibt die fortsetzbare Wiederherstellung.

Ohne explizite Auswahl: Small fuer Diktate und Base fuer Gespraeche. Fuer hohe Qualitaet mit passender NVIDIA-GPU: full large-v3 fuer beide Funktionen, CUDA und FlashAttention. Nur eine gemeinsame serialisierte Modellinstanz wird geladen. Full large-v3 auf CPU ist fuer laengere Gespraeche sehr langsam und wird nicht automatisch ausgewaehlt. Ein explizit ausgewaehltes fehlendes Modell wird nicht still ersetzt.

Silero erkennt Sprache auf beiden Tonspuren, bevor Whisper die Abschnitte transkribiert. Das Fenster zeigt den Verarbeitungsrueckstand auch nach dem Stoppen. Sobald die Verarbeitung fertig ist, laesst sich die Datei direkt oeffnen oder im Explorer markieren.

Beispielmessung: RTX 500 Ada Laptop 4 GB, full large-v3 mit ca. 3571 MiB GPU-Belegung. Ein ca. 27-minuetiger Zweikanallauf wurde in ca. 4:45 Minuten verarbeitet. Synthetischer Satz: ca. 8,6 statt 38,5 Sekunden auf CPU, einschliesslich Modellladen. Das sind Werte eines Rechners, keine allgemeine Echtzeit- oder Qualitaetsgarantie.

Persoenliche Einstellungen, Audios, Transkripte und Wiederaufnahmestaende gehoeren ausschliesslich in den lokalen Datenordner. [AGENTS.md](AGENTS.md) enthaelt die Regeln fuer KI-Agenten.

## Herkunft

Eigenstaendige Anpassung von [echobrain-de/blitztext](https://github.com/echobrain-de/blitztext), inspiriert von [Christoph Magnussen / Blackboat](https://github.com/cmagnussen/blitztext-app). Keine offizielle Blackboat-Windows-Version. MIT-Lizenz und Herkunftshinweise bleiben erhalten: [LICENSE](LICENSE), [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

83 automatisierte Tests bestanden. In einem Ausschnitt mit drei Stimmen aus der [sherpa-onnx-Referenzaufnahme](https://k2-fsa.github.io/sherpa/onnx/speaker-diarization/models.html) ergab der lokale Test an vier bekannten Sprechstellen die Folge 1, 2, 3, 1 im gespeicherten Markdown. Die Zuverlässigkeit in Meetings hängt unter anderem von der Tonqualität und gleichzeitigem Sprechen ab.
