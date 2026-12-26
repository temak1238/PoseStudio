# Funktionsliste für den Umbau

Was die heutigen Programme können und die neue App können muss, bevor sie abgelöst werden (Stufe 5). Quelle: Oberflächen des Windows-Programms
und beider Tablet-Apps, Stand 0.23.37. Vor dem Abschluss jeder Stufe den Bereich noch einmal mit dem alten Code vergleichen und Fehlendes ergänzen.

Zeichen: ✅ fertig · ◐ teilweise · ☐ offen

## Rahmen (Stufe 1)

- ✅ Drei Bereiche, Bedienfeld rechts (quer) oder unten (hochkant), einklappbar
- ✅ Design Automatisch/Hell/Dunkel, Größe der Bedienung 60–130 % ohne Neustart
- ✅ Abschnitte einklappbar, Zustand bleibt gemerkt
- ✅ Einstellungen im eigenen Ordner `PoseStudio-Neu`; die Daten der heutigen Apps bleiben unberührt
- ✅ Tastenkürzel: Strg+Z / Strg+Y, Esc schließt Dialoge; in der Ansicht Alt = Licht, Strg = gewähltes Körperteil bewegen, Umschalt = Objekt drehen
- ☐ „Generieren“ und „Ergebnisse“ in ein eigenes Fenster lösen (nur PC, noch offen)
- ✅ Updates suchen, Version überspringen; portabler Ordner „Daten“ (nur in der endgültigen Ausgabe)

## Posieren (Stufe 2)

**Ansicht**
- ✅ Drehen, Zoomen, Verschieben mit Finger und Maus; Körperteil wählen und ziehen; Rückgängig/Wiederholen
- ✅ Kamera Vorne, 3/4, Seite, Hinten, ganze Figur; Abstand, Neigung, Brennweite
- ✅ Kamera Oben, Porträt, Gegenlicht-Schnellwahl; Kamera an Foto anpassen
- ✅ Bildausschnitt im Exportformat, Hilfslinien weiterer Formate, Horizontlinie
- ✅ Lichtquelle zeigen und mit Alt + ziehen bewegen; Licht dreht mit der Kamera
- ✅ Selbstkollision ein/aus; automatisch auf den Boden stellen; Figur per Klick wählen oder sperren

**Pose**
- ✅ Vorlagen mit Vorschaubild, Suche, Kategorien, ★ eigene; speichern, laden, spiegeln, Grundposition
- ✅ Gelenk-Regler, Gelenk zurücksetzen, Position der Figur, Körperteil wählen
- ✅ Handhaltungen links/rechts, Finger einzeln
- ✅ Objekt in der Hand (Auswahl, Halten, Lage, Farbe); Sitzblock
- ✅ Referenzfoto je Figur mit Deckkraft; Pose aus Foto (MediaPipe, RTMW3D, Finger)

**Figur, Kleidung, Haare**
- ✅ Mehrere Figuren: neu, duplizieren, entfernen, wählen
- ✅ Figurenstil, Gesicht, Körper-, Haar- und Augenfarbe
- ✅ Körperform und Proportionen, zurücksetzen
- ✅ Kleidung: Oberteil, Unterteil, Kleid, Schuhe, Strümpfe, Kopf, Farben, Schnellwahl (Freizeit, Schuluniform, Ohne)
- ✅ Frisuren mit Vorschaubild, Pony, Länge, Strähnen neu würfeln
- ✅ Wind und Schwung mit Schnellwahl; Haare und Stoff live, beim Ziehen einfrieren, eingefroren, neu berechnen

**Szene**
- ✅ Alle Kulissen, Einrichtung des Innenraums
- ✅ Darstellung Normal, Cel-Shading, 2D flach, Strichzeichnung mit Konturstärke
- ✅ Tageszeit, Sonnenhöhe, Richtung, Helligkeit, Grundhelligkeit, Schatten mit Stärke und Weichheit
- ✅ Raum- und Studiofarbe, Bodenbelag, Raumbreite, Wandabstand
- ✅ Hintergrundfarbe und -bild mit Einpassung; Boden mit Raster

**Ausgabe**
- ✅ Export als JPG/PNG in mehreren Formaten und KI-Auflösungen, eigene Größe, Qualität, Dateiname, Zielordner je PC
- ✅ Durchsichtiger Hintergrund; ControlNet-Bilder (3D-Pose, Regionen)
- ✅ „Speichern“ ohne Nachfrage in `Tablet\<Name>_<Datum_Uhrzeit>`: alle Bilder für die Swarm-App und die Szene; „Öffnen“ zeigt sie als Kacheln

## Generieren und Ergebnisse (Stufe 3)

- ✅ Server verbinden, Profile speichern/löschen, aus Historie übernehmen, Listen neu einlesen
- ✅ Prompt, Negativ-Prompt, Charakter, Stil, Text je Figur (Regionen), Tag-Vorschläge, Textverlauf
- ✅ Modell und LoRAs mit Vorschaubild, Suche, Ordnerfilter; LoRA-Stärke und Trigger-Wörter; Umbau für Anima 2.9B/3.8B
- ✅ Bildformat, Steps, CFG, Sampler, Scheduler, VAE, Seed, Anzahl
- ✅ Init-Bild: Szene, eigenes Bild, Creativity, Rauschen und Körnung für Hintergrund und Boden
- ✅ ControlNet: Modell je Familie, Vorverarbeitung, eigenes Bild, Stärke/Start/Ende
- ✅ Refiner für Gesicht, Hände und eigene Bereiche mit Prompt, LoRA und Vorlagen
- ✅ Nachbessern: Modell, VAE, Upscaler, Steps/CFG, Kacheln, Turbo-Modelle
- ✅ Warteschlange mit Fortschritt, Abbrechen, Leeren; Hintergrunddienst am Tablet
- ✅ Ergebnisse: Kacheln, Vergrößern, Stern, Details mit Kopieren, Seed/Einstellungen übernehmen, Ordner, Aufräumen
- ✅ Aus einem SwarmUI-Bild übernehmen (auch nur Prompts)
- ✅ Ablage im Speicherordner: Kopien neuer Bilder samt Angaben, „Bilder von dort einlesen“

## Bearbeiten, Video, Assistent (Stufe 4)

- ✅ Bearbeiter: Maske malen, Bild erweitern, Bild einfügen, Varianten, Modellwahl, Auflösung Fein/1,5×/2×, fremde Bilder
- ✅ Video aus Ergebnissen: Start-/Endbild, Länge, Modell; abspielen
- ✅ Prompt verbessern, Bild → Prompt (Sprachmodell)
- ✅ Charakter- und Künstler-Suche (AnimaDex)

## Umstieg (Stufe 5)

- ◐ Einstellungen, Vorlagen, Server, Profile, Ordner, Warteschlange und Ergebnisse übernehmen, vorher sichern (am PC mit echten Einstellungen geprüft, am Tablet offen)
- ◐ Update-Funktion am PC, Update-Hinweis am Tablet (gebaut, Prüfung mit einem echten Release offen)
- ✅ Kopien fertiger Bilder mit allen Angaben im Ergebnis-Ordner, wieder einlesbar
- ☐ Release-Skripte umstellen, Release 0.24.0, alte Projekte entfernen
