# Konzept: Einheitliche Basis (Avalonia) für PC und Tablet

Stand: 2026-12-26 · Stufe 0 (Prototyp der 3D-Ansicht) am Tablet getestet, Stufe 1 (Grundgerüst) vom Benutzer abgenommen, Stufe 2 (Posieren) gebaut, Stufe 3 (Generieren und Ergebnisse) am Tablet getestet, Stufe 4 (Bearbeiter, Video, Sprachmodell, AnimaDex) gebaut, Test am Tablet offen

## Ziel

Heute hat Pose Studio drei Oberflächen in drei Techniken. Jede neue Funktion wird zwei- bis dreimal gebaut und verhält sich überall etwas
anders. Künftig gibt es **eine Oberfläche in Avalonia** für Windows und Android: gleiche Bedienung, gleiche Funktionen, eine Version.

## Ausgangslage

| Teil | Technik | Zeilen C# | Zukunft |
|---|---|---|---|
| `PoseStudio.Core` (Figur, Posen, Haare, Kleidung, Kulissen) | .NET, ohne Oberfläche | 9.500 | bleibt |
| `PoseStudio.Render` (3D-Renderer) | OpenGL ES | 1.400 | bleibt |
| `PoseStudio.SwarmCore` (SwarmUI, Prompts, Ergebnisse, Video) | .NET, ohne Oberfläche | 4.300 | bleibt |
| `PoseStudio` (Windows) | WPF | 15.900, davon rund 4.000 Testmodi | wird ersetzt |
| `PoseStudio.Mobile` (Posieren) | Android direkt | 3.100 | wird ersetzt |
| `PoseStudio.Tablet` (Swarm) | .NET MAUI | 6.600 | wird ersetzt |

Die schwierige Technik (Figur, Renderer, SwarmUI-Anbindung) ist also schon gemeinsam und zieht unverändert um. Neu entstehen die
Oberflächen: aus rund 21.000 Zeilen in drei Techniken wird ein Satz Ansichten.

## Zielbild

### Eine App statt zwei

Am Tablet werden „Posieren“ und „Swarm“ zu **einer App „Pose Studio“**, wie am PC. Der größte Gewinn: Die Szene geht direkt in die
Generierung. Heute muss sie als Vorlage gespeichert und in der anderen App wieder ausgewählt werden.

### Aufbau

Drei Bereiche, immer an derselben Stelle umschaltbar:

| Bereich | Inhalt |
|---|---|
| **Posieren** | 3D-Ansicht; Reiter Pose, Figur, Kleidung, Haare, Szene, Kamera; Gelenk-Regler; Vorlagen; Pose aus Foto |
| **Generieren** | Prompt, Modell und LoRAs, Vorlage/Init-Bild/ControlNet, Feinschliff, Warteschlange |
| **Ergebnisse** | Kacheln, Vergrößern, Details, Bearbeiten (Inpaint, Erweitern, Einfügen), Video |

- **PC und Tablet quer:** Ansicht in der Mitte, Bedienfeld an der Seite, einklappbar. **Tablet hochkant:** Bedienfeld unten.
- **Menü ☰** wie in StichIT: Dateien und Ordner, Design (Automatisch/Hell/Dunkel), Größe der Bedienung, Updates, Version.
- **Größe der Bedienung** wirkt sofort und ohne Neustart, auch am PC. Die 3D-Ansicht wird davon nicht unscharf.
- **PC-Vorteile bleiben:** Tastenkürzel, Mausrad, Ziehen und Ablegen von Bildern. „Generieren“ und „Ergebnisse“ lassen sich in ein eigenes
  Fenster lösen (zweiter Bildschirm), wie heute das SwarmUI-Fenster.
- **Aussehen:** Farben und Bausteine aus `Plan-Design.md`; Regler immer mit Zahlenfeld (`NumberSlider` aus StichIT).

### Festgelegt am Mockup (2026-12-26)

- Die Aufteilung in die drei Bereiche ist vom Benutzer bestätigt.
- **„Generieren“** steht nur im Bereich Generieren, fest am unteren Rand des Bedienfelds und nicht in der Kopfleiste.
- **Keine Option entfällt oder wird versteckt:** Die Reiter Prompt, Modell, Vorlage und Feinschliff zeigen alles, was SwarmUI-Fenster und Tablet-App
  heute können. Einstellungen von Init-Bild, ControlNet und Bereichs-Refinern erscheinen, sobald sie eingeschaltet sind.
- **Abschnitte und Bereiche** (Gesicht, Hände, LoRAs …) sind einklappbar, mit ihrem Namen als Überschrift und eigenem Schalter.
- **Trigger-Wörter** stehen bei der LoRA, zu der sie gehören. Der Ordnerfilter sitzt in der Modell-/LoRA-Auswahl (Kacheln mit Suche).
- **Nachbessern** startet sofort. Die Einstellungen dazu stehen getrennt unter Feinschliff und sind über einen kleinen Knopf daneben erreichbar.
- **„Prompt aus diesem Bild“** nimmt das gewählte Ergebnis, „Prompt aus Bilddatei …“ im Reiter Prompt öffnet die Dateiauswahl.
- **Details zum Bild** bleiben ein eigenes Fenster mit Kopierknöpfen.

### Projekte

| Projekt | Inhalt |
|---|---|
| `PoseStudio.Core`, `.Render`, `.SwarmCore` | wie heute |
| `PoseStudio.App` (neu) | alle Ansichten, Bausteine, Zustand – einmal für beide Geräte |
| `PoseStudio.Desktop` (neu) | Start unter Windows; EXE heißt weiter `PoseStudio.exe` |
| `PoseStudio.Android` (neu) | Start unter Android, Hintergrunddienst, Ordnerzugriff |
| `tests` (neu) | Oberflächentests ohne Bildschirm (Avalonia.Headless) und die heutigen Testmodi |

Zustand und Abläufe (Szene, Auswahl, Rückgängig, Warteschlange) kommen in eigene Klassen und nicht mehr in die Fenster. Heute stecken
sie in `MainWindow.xaml.cs` (3.200 Zeilen) und `MainPage.cs` (1.800 Zeilen) doppelt.

## Risiken und wie wir sie klären

| Risiko | Warum | Weg |
|---|---|---|
| **3D-Ansicht in Avalonia am Tablet** | Avalonia bietet dafür `OpenGlControlBase`; mit unserem Renderer noch nicht erprobt | Prototyp. Ersatz 1: Bild im Hintergrund rechnen und anzeigen, wie heute am PC. Ersatz 2: Android-3D-Fläche einbetten, dann können Knöpfe schlechter darüber schweben |
| **Tempo beim Ziehen** | Die Posieren-App braucht CoreCLR. Mit der üblichen Android-Laufzeit (Mono) hing das Ziehen 0,4–1 s nach, mit CoreCLR waren es 31 ms. StichIT läuft mit Mono; ob Avalonia mit CoreCLR stabil läuft, ist offen | Prototyp, von Anfang an messen |
| **Bearbeiter mit Stift** | Maske malen muss bei großen Bildern flüssig sein; PC nutzt dafür ein WPF-Element, das es in Avalonia nicht gibt | eigene Zeichenfläche nach `InpaintCanvas` (Tablet) und `PatternView` (StichIT) |
| **Videos abspielen** | In den verwendeten Avalonia-Paketen steckt kein Videospieler | Standbild in der App, Abspielen im Videoprogramm des Geräts. Am Tablet ist das heute schon so, am PC fiele der eingebaute Spieler vorerst weg |
| **Skia-Version** | Der PC nutzt SkiaSharp 4, Avalonia 12 bringt SkiaSharp 3 mit | auf die Version von Avalonia gehen, Bildfunktionen nachtesten |
| **Funktionen gehen verloren** | viele kleine Dinge sind über Monate gewachsen | Funktionsliste vor Stufe 1, jede Stufe wird daran abgehakt |

## Umstieg ohne Verlust

- **Alte Apps laufen weiter,** bis die neue alles kann. Fehler werden dort behoben, neue Funktionen kommen nur noch in die neue Basis.
- **Testversionen** erscheinen als „Pre-release“. Der Update-Hinweis in den heutigen Apps nimmt nur das neueste normale Release, Testversionen
  stören also nicht. Am Tablet läuft die Testversion als eigene App daneben, am PC in einem eigenen Ordner mit einer Kopie der Einstellungen.
- **PC:** `%APPDATA%\PoseStudio` (Einstellungen, Vorlagen) und der portable Ordner „Daten“ werden übernommen, Szenen und Vorlagen behalten ihr
  Format. Der heutige Updater kann auf die neue Version aktualisieren, solange EXE- und Paketname gleich bleiben.
- **Tablet:** Die neue App ersetzt am Ende **Pose Studio Swarm** (gleiche Kennung, gleicher Schlüssel). So bleiben Server, Profile, Prompts,
  Warteschlange, Ergebnisse und Ordner-Freigaben erhalten. Eigene Posen liegen im gemeinsamen Ordner und sind sofort da. Nur die zuletzt offene
  Szene der Posieren-App muss man dort vorher als Vorlage speichern. Die Posieren-App wird danach von Hand deinstalliert.
- **Obtainium:** Die APK heißt beim Umstieg weiter `PoseStudioSwarm-<Version>.apk`, sonst greifen die eingestellten Filter und der Update-Hinweis der alten
  App nicht mehr.
- Vor dem ersten Start sichert die neue Version die alten Einstellungen.

## Stufen

Jede Stufe endet mit etwas, das du ausprobieren kannst. Erst danach geht es weiter.

| | Inhalt | Fertig, wenn |
|---|---|---|
| **0** | **Prototyp:** 3D-Ansicht mit Figur, Wald-Kulisse, Drehen, Zoomen, Ziehen und einem schwebenden Bedienfeld, auf PC und Tablet | auf deinem Tablet so flüssig wie die Posieren-App; Drehen des Geräts und Wechsel in andere Apps ohne Absturz; CoreCLR-Frage geklärt |
| **1** | **Grundgerüst:** Rahmen, Menü, Design, Größe der Bedienung, Bausteine, Einstellungen, Funktionsliste | Rahmen auf beiden Geräten quer und hochkant |
| **2** | **Posieren** komplett, einschließlich Vorlagen, Pose aus Foto, Speichern und Export | ersetzt die Posieren-App und das Windows-Hauptfenster |
| **3** | **Generieren und Ergebnisse,** Hintergrunddienst, Szene direkt als Vorlage | normale Bildgenerierung vollständig möglich |
| **4** | **Bearbeiter, Video, Prompt verbessern,** Charakter- und Künstler-Finder | Funktionsliste vollständig abgehakt |
| **5** | **Umstieg:** Übernahme der Daten, Updater, Release 0.24.0; alte Projekte entfernen | ein Release mit einer EXE und einer APK |

Stufe 0 entscheidet: Läuft die 3D-Ansicht am Tablet nicht gut genug, bleibt es bei den heutigen Apps und nur wenig Arbeit ist verloren.

### Stand Stufe 0 (2026-12-26)

- Projekte `PoseStudio.App`, `.Desktop` und `.Android`. Die 3D-Ansicht läuft in `OpenGlControlBase` direkt mit dem vorhandenen Renderer, Bedienelemente
  schweben darüber, die Größe der Bedienung wirkt sofort. Am PC mit Maus und Messlauf geprüft.
- Zwei Tablet-Fassungen nebeneinander: „Pose Test A“ (CoreCLR) und „Pose Test B“ (Mono, `-p:PoseStudioMono=true`). Der Messlauf in der App liefert
  Bilder je Sekunde beim Drehen und beim Ziehen der Hand.
- Dabei gefunden und behoben: Das Übersetzen der Kulissen-Shader hielt Windows beim Start über 10 s an (seit 0.23.34). Jetzt ein kleines Programm je
  Oberfläche, erst bei Bedarf.
- Test am Tablet durch den Benutzer (Adreno 732, 1600 × 2474): CoreCLR flüssig, Zieh-Schritt 21 ms, 27 Bilder/s (Schnee). Mono unbrauchbar, Zieh-Schritt
  575 ms, 2 Bilder/s (Wald). **Festlegung: CoreCLR.** Die Laufzeit-Anzeige im Prototyp stimmt nicht, sie zeigt auch bei Mono „CoreCLR“.
- Drehen des Geräts und Wechsel in andere Apps vom Benutzer bestätigt. Ohne Kulisse 133 Bilder/s beim Drehen, mit Kulisse 23–27; dazu flackerten
  Schatten der Kulisse. Beides in Stufe 1 bearbeitet.

### Stand Stufe 1 (2026-12-26)

- Rahmen mit den drei Bereichen, Bedienfeld quer rechts und hochkant unten, einklappbar; Menü mit Design, Größe der Bedienung und Messlauf;
  Bausteine in `Kit.cs`, Einstellungen in `Settings.cs`. Im Bereich Posieren gehen schon Szene, Kamera, Ziehen und Rückgängig.
- `docs/Funktionsliste.md` ist die Liste, an der jede weitere Stufe abgehakt wird.
- Flackern: Die dunklen Flecken unter Bäumen lagen auf gleicher Höhe übereinander und wechselten sich ab. Jetzt gewinnt immer der dunkelste.
- Tempo: Muster aus einer Zufallstabelle statt vier Berechnungen je Abfrage, verdeckte Flächen und Himmel werden nicht mehr berechnet. In Software etwa
  doppelt so schnell; das Muster im Detail weicht leicht ab. Reicht das nicht, zeichnet die Ansicht beim Bewegen gröber und in Ruhe wieder scharf.
- Tests in `tests/PoseStudio.Tests`: Rahmen in beiden Lagen bei 60, 100 und 130 %, Einstellungen, Flackern der Kulissen.
- Messung am Tablet: ganze Ansicht (1600 × 2352) im Schnee 93 Bilder/s beim Drehen statt 27, mit offenem Bedienfeld 125–143. Beim Ziehen der Hand 41–44 Bilder/s;
  dort bremst das Berechnen der Figur (17–18 ms je Schritt), nicht die Grafik.
- Vom Benutzer bestätigt: Es flackert nichts mehr.

### Stand Stufe 2 (2026-12-26)

- Bereich Posieren vollständig nach `docs/Funktionsliste.md`: Vorlagen und Frisuren mit Bildern, Gelenke, Hände, mehrere Figuren, Körper, Kleidung, Haare,
  Objekte, Szene, Kamera, Pose aus Foto, Szene öffnen/speichern, Export und Vorlage für die heutige Swarm-App.
- Der Zustand steckt in `Scene.cs` ohne Oberfläche. Rückgängig gilt dadurch auch für Kleidung, Frisur, Körper und Figuren, nicht nur für die Pose.
- Szenen und eigene Vorlagen haben das Format der heutigen Programme. Am PC werden deren Vorlagen mitgelesen, aber nie verändert.
- Beim Ziehen bewegen sich Haare und Stoff starr mit und werden beim Loslassen berechnet (einstellbar). Das soll das Ziehen am Tablet beschleunigen.
- Am PC bewegt Ziehen am Körper direkt das Körperteil wie am Tablet; das heutige Windows-Programm verlangt dafür Strg.
- Testmodus `--pose-test <Ordner>` am PC: Vorschaubilder, Foto-Erkennung und Export mit der echten 3D-Ansicht.
- Rückmeldung des Benutzers: „Speichern“ legt wie früher mit einem Tipp alles zusammen in den Unterordner. Dort liegt jetzt auch `szene.pose.json`, damit sich
  der Stand wieder öffnen lässt. Einzelne Szenen-Dateien bleiben über das Menü möglich.

## Testen

- Oberflächentests ohne Bildschirm für beide Größen (quer und hochkant), wie in StichIT.
- Die heutigen Testmodi (Figur, Frisuren, Kulissen, Cel-Shading, ControlNet, Ziehen) laufen gegen Kern und Renderer weiter. Bilder der alten und
  neuen Fassung müssen gleich aussehen, da der Renderer derselbe ist.
- Am Tablet testet der Benutzer, denn der Android-Emulator startet auf der Entwicklungs-VM nicht.

## Offene Entscheidungen

| | Frage | Empfehlung |
|---|---|---|
| 1 | Eine Tablet-App oder weiter zwei? | **eine** |
| 2 | Generieren am PC im Hauptfenster oder getrennt? | **im Hauptfenster, abtrennbar** |
| 3 | Videos in der App abspielen? | **zuerst über das Videoprogramm des Geräts** |
| 4 | Neue Funktionen während des Umbaus? | **nur noch Fehlerbehebungen in den alten Apps** |
| 5 | Name am Tablet | **„Pose Studio“** statt „Pose Studio Swarm“ |

## Nicht Teil des Umbaus

Neue Funktionen, neues Dateiformat, eine gemeinsame Bibliothek mit StichIT und VektorStudio. Bausteine wie `NumberSlider` werden zunächst
übernommen; ein gemeinsames Paket lohnt sich erst, wenn alle drei Programme stabil auf derselben Basis laufen.

### Stand Stufe 3 (2026-12-26)

- „Generieren“ mit den Reitern Prompt, Modell, Vorlage und Feinschliff; „Ergebnisse“ mit Kacheln, Großansicht, Nachbessern, Stern, Details und Aufräumen.
- Die 3D-Ansicht bleibt unter den anderen Bereichen aktiv, weil sie Init-Bild, Steuerbild und Figurenmasken direkt für den Auftrag zeichnet. Der Umweg über Dateien entfällt.
- Die Warteschlange übersteht Verbindungsabbruch und Neustart: Fertige Bilder kommen aus der Historie des Servers, verlorene werden neu gerechnet.
- Beim ersten Start am PC werden die SwarmUI-Einstellungen des bisherigen Programms gelesen, aber nie verändert.
- Geprüft mit einem nachgebauten SwarmUI-Server (`tests/PoseStudio.Tests/FakeSwarm.cs`) und einem echten Bild (`--swarm-test <Ordner>`). Am Tablet noch zu prüfen: Hintergrunddienst, Galerie, Teilen, Bildschirmtastatur.
- Rückmeldung 2026-12-26: Server sowie Schritte, CFG, Sampler und Scheduler („0 = Standard“) stehen nicht mehr im Reiter Modell, sondern in eigenen Fenstern aus dem Menü links oben. Abweichungen vom Standard zeigt der Reiter als kurze Zeile.

### Stand Stufe 4 (2026-12-26)

- AnimaDex-Suche an den Feldern Charakter und Künstler (auch je Figur); „Verbessern …“ und „Bild → Prompt …“ am Prompt, Anbindung des Sprachmodells in eigenem Fenster aus dem Menü.
- Video und Bearbeiter öffnen sich aus dem gewählten Ergebnis, der Bearbeiter auch mit einem fremden Bild. Videos spielt weiterhin das Programm des Geräts ab.
- Bearbeiter: Die Striche werden als Liste geführt; Maske und Skizze entstehen für den Auftrag in voller Bildgröße, die Ansicht rechnet mit höchstens 1400 Punkten.
- Hochkant füllen die Abschnitte des Bedienfelds zwei Spalten ohne Lücken (`ColumnPanel`).
- Unter Windows nie aus zwei Threads gleichzeitig zeichnen: ANGLE stürzt sonst ab. Die Tests mit Grafikkontext laufen deshalb nacheinander.
- Am Tablet noch zu prüfen: Malen mit dem Finger, Ablage des API-Schlüssels im Android Keystore, Tempo bei großen Bildern.
- Rückmeldung 2026-12-26: Beim Scrollen wurden Regler und Felder mitbedient. Regler folgen dem Finger jetzt erst bei waagerechter Bewegung, Felder öffnen sich erst beim Antippen, das Mausrad verstellt keine Felder (`TouchGuard`).
- Rückmeldung 2026-12-26 zu Test 6: Die Leiste unter dem Bild zeigt auch das laufende und wartende Bilder; ein gewähltes Bild bleibt stehen, bis man das laufende antippt. LoRAs sind einzeln einklappbar (Bild und Name).
- Rückmeldung 2026-12-26: Schritte, CFG, Sampler und Scheduler sind pro Bild im Reiter Modell einstellbar; das Fenster „Standardwerte“ legt fest, was „Standard“ dort bedeutet. Das Bedienfeld lässt sich an seiner Kante in Breite bzw. Höhe ziehen (`PaneGrip`), Doppeltippen setzt es zurück.

### Stand Stufe 5 (2026-12-26, abgeschlossen)

Umstieg vom Benutzer auf PC und Tablet bestätigt. Die früheren Projekte `PoseStudio` (WPF), `PoseStudio.Tablet` und `PoseStudio.Mobile` sind entfernt; ihr letzter Stand liegt unter dem Tag `v0.24.1`.

- `-p:PoseStudioFinal=true` baut die endgültige Ausgabe: am PC `PoseStudio.exe`, am Tablet die Kennung der Swarm-App (`Edition.cs`). Ohne die Angabe entsteht weiter die getrennte Testversion.
- `Takeover` liest beim ersten Start die alten Einstellungen, sichert sie nach `Sicherung-vor-Umstieg` und verändert die Originale nie. Ergebnisse werden nicht kopiert, die App arbeitet im bisherigen Ordner weiter.
- Nicht übernommen wird am Tablet der API-Schlüssel des Sprachmodells (anderer Speicher).
- Am Tablet gibt es nach dem Umstieg keinen Weg zurück zur alten App, ohne sie neu zu installieren. Vorher dort eine Sicherung anlegen.
