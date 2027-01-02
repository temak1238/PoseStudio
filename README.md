# Pose Studio

3D-Figuren posieren, daraus Bilder mit KI erzeugen und die Ergebnisse weiterbearbeiten: ein Programm für Windows und Android-Tablets, mit gleicher Bedienung auf beiden.

Zum Generieren braucht es einen eigenen [SwarmUI](https://github.com/mcmonkeyprojects/SwarmUI)-Server im Heimnetz. Posieren und Exportieren geht ohne.

## Download

Fertige Pakete unter [Releases](https://github.com/temak1238/PoseStudio/releases/latest):

- **Windows:** `PoseStudio-<Version>-win-x64.zip` entpacken und `PoseStudio.exe` starten. Keine Installation, kein .NET nötig. Die EXE ist nicht signiert, SmartScreen meldet sich deshalb beim ersten Start: „Weitere Informationen“ → „Trotzdem ausführen“.
- **Android 8 oder neuer:** `PoseStudioSwarm-<Version>.apk`, am einfachsten über [Obtainium](https://github.com/ImranR98/Obtainium) mit der Quelle `https://github.com/temak1238/PoseStudio`.

Beim Start sieht Pose Studio nach neuen Versionen. Am PC installiert es sie auf Wunsch selbst, am Tablet öffnet es die Release-Seite. Abschalten lässt sich das im Menü.

### Umstieg von 0.23 oder älter

Ab 0.24.0 ersetzt diese App das bisherige Windows-Programm und beide Tablet-Apps.

- Beim ersten Start übernimmt sie Einstellungen, SwarmUI-Server, Profile, Prompts, Ordner, offene Aufträge und Ergebnisse. Die alten Einstellungen bleiben unverändert und liegen zusätzlich unter `Sicherung-vor-Umstieg` im Datenordner.
- Am Tablet aktualisiert die APK die App „Pose Studio Swarm“. Den API-Schlüssel für das Sprachmodell dort einmal neu eintragen. „Pose Studio Posieren“ wird nicht mehr gebraucht und kann deinstalliert werden.

## Bedienung

Drei Bereiche, dazu das Menü links oben. Das Bedienfeld lässt sich an seiner Kante größer und kleiner ziehen, Doppeltippen setzt es zurück.

### Posieren

- Ein Körperteil antippen wählt es, ziehen bewegt es. Hand und Fuß nehmen den ganzen Arm oder das ganze Bein mit, das Becken verschiebt die Figur. Ins Leere ziehen dreht die Ansicht, zwei Finger oder das Mausrad zoomen.
- Am PC: Alt + ziehen bewegt das Licht, Strg + ziehen das gewählte Körperteil, Umschalt + ziehen dreht den Gegenstand in der Hand. Strg+Z und Strg+Y gehen vor und zurück.
- **Pose:** 114 Vorlagen, eigene Vorlagen, Regler je Gelenk, Handhaltungen und einzelne Finger, Gegenstände in der Hand, Pose aus einem Foto
- **Figur, Kleidung, Haare:** Gliederpuppe, Mensch, Anime, Glatt und Realistisch; Körperform, Kleidung, Frisuren mit Wind und Schwung; mehrere Figuren
- **Szene und Kamera:** Fotostudio, Landschaften, Innenraum und Straße, Licht mit Tageszeit, Darstellung normal, Cel-Shading, 2D oder Strichzeichnung
- **Speichern** legt die Szene mit allen Bildern in den Unterordner `Tablet` des gewählten Ordners, **Bild exportieren** erzeugt JPG oder PNG in mehreren Formaten, auf Wunsch mit ControlNet-Bildern.

### Generieren

- Quelle ist die Szene, ein eigenes Bild oder nur der Prompt.
- Modelle und LoRAs mit Vorschaubildern, ControlNet, Prompt je Figur, Refiner für Gesicht und Hände, Profile, Übernahme aus der SwarmUI-Historie, Vorschläge für Danbooru-Tags
- Steht ein Wert auf „Standard“, gilt der aus dem Menü unter „Standardwerte …“, sonst der des Modells.
- Charaktere und Künstler lassen sich über eine eigene [AnimaDex](https://github.com/zetaneko/AnimaDex)-Instanz suchen (Lupe neben dem Feld) und mit ✕ wieder entfernen.
- **Verbessern** und **Bild → Prompt** nutzen ein Sprachmodell: OpenAI mit eigenem API-Schlüssel oder einen eigenen Server wie Ollama. Mit OpenAI gehen Prompt und gewählte Bilder dorthin. Der Schlüssel wird verschlüsselt auf dem Gerät gespeichert.
- Aufträge laufen in einer Warteschlange. Nach einem Verbindungsabbruch oder Neustart holt die App fertige Bilder vom Server nach.

### Ergebnisse

- **Ordner nach Format (Schalter im Fenster „SwarmUI-Server“):** SwarmUI legt neue Bilder in Unterordner Hoch, Quer und Quadrat
- **Gemeinsame Liste für PC und Tablet:** Wird der Zielordner synchronisiert (z. B. mit Syncthing), zeigen beide dieselben Ergebnisse. Der PC schreibt in `SwarmUI`, das Tablet in `SwarmUI-Tablet`, gelesen wird beides. Löschen gilt auf beiden. Das Tablet behält selbst nur die zuletzt angesehenen Bilder
- Groß ansehen, nachbessern, mit Stern markieren, Seed und Einstellungen übernehmen, aufräumen
- **Bearbeiten:** Stellen übermalen und neu zeichnen, das Bild erweitern oder ein anderes einfügen, auch bei fremden Bildern
- **Video daraus:** mit den Videomodellen des Servers, z. B. MiniMax H3 oder Wan

## Daten

- Windows: `%APPDATA%\PoseStudio`. Liegt neben `PoseStudio.exe` ein Ordner `Daten`, gilt stattdessen dieser (portabel, z. B. zum Synchronisieren).
- Bilder und Vorlagen liegen im Ordner aus dem Menü, am PC ohne Auswahl unter `Bilder\PoseStudio`.

## Optional: genauere Pose aus Foto

Eingebaut ist MediaPipe (Apache 2.0). Genauer, besonders bei Händen, ist RTMW3D. Die Dateien sind wegen ihrer Lizenz (nur nicht-kommerziell) und Größe (etwa 470 MB) nicht enthalten. Beide in einen Ordner legen und unter Pose → „RTMW3D einrichten …“ auswählen:

- `rtmw3d-x.onnx` – von [huggingface.co/Soykaf/RTMW3D-x](https://huggingface.co/Soykaf/RTMW3D-x) die Datei `rtmw3d-x_8xb64_cocktail14-384x288-b0a0eab7_20240626.onnx`, umbenannt
- `yolox-m-humanart.onnx` – aus [yolox_m_8xb8-300e_humanart-c2c7a14a.zip](https://download.openmmlab.com/mmpose/v1/projects/rtmposev1/onnx_sdk/yolox_m_8xb8-300e_humanart-c2c7a14a.zip) die Datei `end2end.onnx`, umbenannt

## Anima 2.9B und 3.8B

Diese Modelle haben mehr Blöcke als die üblichen 28. ControlNets und LoRAs wirken dort nur als umgebaute Kopie `<Name>-2.9B` bzw. `<Name>-3.8B`, die `tools/anima-remap` anlegt. Pose Studio nimmt die passende Kopie von selbst.

## Entwicklung

- .NET 10, Avalonia, OpenGL ES über Silk.NET (Windows: ANGLE), SkiaSharp, ONNX Runtime
- `src/PoseStudio.App` – gemeinsame Oberfläche, `src/PoseStudio.Desktop` und `src/PoseStudio.Android` – Startprojekte
- `src/PoseStudio.Core` – Figuren, Posen, Haare, Stoff; `src/PoseStudio.Render` – Zeichnen; `src/PoseStudio.SwarmCore` – SwarmUI, Prompts, Ergebnisse
- Tests: `dotnet test tests/PoseStudio.Tests`. Selbsttests der EXE: `--pose-test <Ordner>`, `--swarm-test <Ordner>` (braucht einen Server)
- Ohne `-p:PoseStudioFinal=true` entsteht eine getrennte Testversion mit eigenem Datenordner.
- Release: Version in `Directory.Build.props` hochzählen, committen, `build\Publish-GitHub.ps1`

## Lizenz

MIT, siehe `LICENSE`. Modelle und Bibliotheken von Dritten stehen unter ihren eigenen Lizenzen, siehe `src/PoseStudio.App/Models/README-Modelle.txt`.
