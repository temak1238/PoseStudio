# Plan: Videos aus fertigen Bildern (Image-to-Video über SwarmUI)

Stand: 2026-12-19 · Status: Stufe 0 (Modelle, Probelauf, Start-/Endbild-Test) erledigt, **Stufe 1 (PC) umgesetzt** · Basis: Pose Studio 0.23.20

### Umsetzung Stufe 1 (PC)
- `SwarmCore/VideoGen.cs`: `VideoFamily` (fps, Bildraster, max. Länge, Schritte/CFG, Ton), `VideoModels` (Erkennung über Architektur,
  passende LoRAs, Turbo-Schritte aus dem Namen, Standard-Turbo), `VideoSettings` (global in `SwarmSettings.Video`, bleibt beim
  Profilwechsel), `VideoRequest` (Größe, Bildzahl, Prompt mit Ton und `<video> <lora:…>`, Parameter, Zeitschätzung).
- `ResultStore`: `.mp4/.webm/.gif/.mov` als Ergebnis, Standbild `<video>.poster`; „Liste leeren“ räumt Videos und Standbilder mit auf.
- PC: `Swarm/VideoWindow.cs` (Knopf „▶ Video“), `Swarm/VideoPlayerWindow.cs` (MediaElement, Schleife, Pause, Bild für Bild, extern öffnen),
  `SwarmWindow.Video.cs`; Kachel mit ▶, Bildaktionen bei Videos aus; Videomodelle erscheinen nicht mehr in der Bild-Modellauswahl.
  Vor dem ersten Lauf mit LoRA je Sitzung einmal `TriggerRefresh`.
- Test: `PoseStudio.exe --video-test <ordner> <bild> [video.mp4] [live]` (Logik, Fenster-Bilder, Player; `live` = echter 2-s-Lauf).
- Wiedergabe braucht Media Foundation – auf dieser VM läuft sie in der Konsolensitzung (bei getrennter RDP-Sitzung 0xC00D11BA, dann Hinweis + „Extern öffnen“).

## Ziel
Ein fertiges Ergebnis aus der SwarmUI-Liste (PC und Tablet) mit wenigen Angaben in einen kurzen Clip
verwandeln: **Bewegungs-Prompt, Videomodell, Größe, Länge**. Das Bild bleibt das erste Bild des Videos,
Figur, Pose und Stil kommen also aus Pose Studio, die Bewegung aus dem Prompt.

## Was der Server heute kann (geprüft am 2026-12-19, nur lesend)
SwarmUI auf `192.168.188.2:7801` (ComfyUI-Backend, **RTX 3060 12 GB**, 64 GB RAM) bietet die Video-Parameter
bereits an. Es ist aber **noch kein Videomodell installiert** (nur Anima und Illustrious/SDXL).

| Gruppe | Parameter | Standard | Nutzen für uns |
|---|---|---|---|
| Image To Video | `videomodel` | – | Modellwahl |
| | `videoswapmodel`, `videoswappercent` | –, 0,5 | Wan 2.2 14B: High-/Low-Noise-Paar |
| | `videoframes` | 24 | Länge (Bilder) |
| | `videosteps`, `videocfg` | 20, 7 | automatisch je Modell (wie Turbo-Erkennung) |
| | `videoresolution` | Image Aspect, Model Res | Größe: Seitenverhältnis vom Bild, Auflösung vom Modell |
| | `videoendimage` | – | optional: Zielbild (Anfang → Ende) |
| Advanced Video | `videofps` | 24 | Länge = Bilder ÷ fps |
| | `videoformat` | h264-mp4 | mp4 (PC + Android spielen das direkt ab) |
| | `videoframeinterpolationmultiplier` / `…method` | 1 / RIFE | flüssiger ohne Mehrkosten beim Modell |
| | `videoboomerang` | aus | Hin-und-zurück-Schleife |
| Video Extend | `videoextendmodel`, `…frameoverlap` | –, 9 | spätere Stufe: Clip verlängern |

Ein vorhandenes Bild wird zum Video, indem es als **Init Image mit Creativity 0** geschickt wird und
`videomodel` gesetzt ist. Dann rechnet SwarmUI kein neues Bild, sondern nur das Video (in Stufe 1 am Server prüfen).
Ergebnis kommt wie bei Bildern über `GenerateText2ImageWS` zurück, nur als `.mp4`/`.webp`.

## Modelle für eine RTX 3060 (12 GB)
| Modell | Größe/Laufzeit (grob, 3060) | Qualität | Bemerkung |
|---|---|---|---|
| **Wan 2.2 TI2V 5B** | passt in 12 GB, ~5–10 min für 5 s 720p | gut | einfachster Einstieg, 24 fps, ein Modell |
| **Wan 2.2 I2V 14B** (fp8/GGUF Q4–Q5 + Lightx2v-4-Step-LoRA) | High+Low-Noise-Paar, RAM-Auslagerung, ~5–15 min für 5 s 480p | sehr gut, auch Anime | beste Bewegung; braucht `videoswapmodel` |
| LTX-Video 2B (0.9.x distilled) | schnell, ~1–2 min | mittel | gut zum Ausprobieren von Prompts |
| Wan 2.1 I2V 14B 480p | wie oben, aber ohne Paar | gut | Vorgänger, nur falls 2.2 Probleme macht |

### MiniMax H3 (Hailuo 3, seit Nov. 2026 offen, laut SwarmUI-Doku das aktuell beste Videomodell)
- **SwarmUI unterstützt H3 direkt** (Doku „Video Model Support“, ComfyUI-Backend). Zwei Varianten:
  - **FL2VA** (erstes/letztes Bild → Video + Ton): genau unser Fall, inkl. `videoendimage`.
    `Comfy-Org/MiniMax-H3 … minimax_h3_fl2va_pruned_int8_convrot.safetensors` (≈ 21 GB).
  - Ref2VA (Referenzbilder/-videos/-ton im Prompt): später, z. B. Charakter aus mehreren Bildern.
  - Turbo-LoRAs 4/8 Steps: `lightx2v/Minimax-h3-Turbo` (oder AnyFlow 2.0 4-Step).
  - Textencoder Qwen3-VL 32B als fp4 (≈ 16 GB) und eigene Video-/Audio-VAE lädt SwarmUI selbst nach.
- Werte: 24 fps, Bilder = 5 + 17n (22 ≈ 1 s, 124 ≈ 5 s, 243 ≈ 10 s, **max. 362 ≈ 15 s**), CFG 1, Sampler `res_multistep`,
  Steps 20 (mit Turbo-LoRA 4–8), Seitenlänge 512–1536, beliebiges Seitenverhältnis.
- **Erzeugt Ton** mit: Geräusche/Musik/Sprache gehören in den Prompt (`overall_soundscape:`, `non_diegetic_music:`,
  Sprache `<d>[English] …</d>`). `audiosilentprefixduration` 0,1 gegen Störgeräusch am Anfang. Langer, strukturierter
  Prompt wirkt am besten (`[Shot 1] …`), kurze gehen auch.
- 3060-Erfahrung aus dem Reddit-Beitrag: 45 s in Fenstern, 1120×640, 4 Steps (AnyFlow) ≈ 25 min – allerdings mit
  **tela** (eigene C++/CUDA-Engine, sfumato-ai/tela, BUSL-1.1, privat frei, INT4-Gewichte 11,8 GB, HTTP-API `/v1/videos`),
  nicht mit ComfyUI. Über SwarmUI/ComfyUI auf der 3060 wird es langsamer sein (int8 21 GB wird ausgelagert) –
  in Stufe 0 messen. RAM am Server ist knapp (64 GB, beim Check 54 GB belegt).
- tela als zweites Backend (eigener Client in SwarmCore für `/v1/videos`) nur, falls SwarmUI zu langsam ist.

Empfehlung: **Wan 2.2 TI2V 5B** (klein, schnell, Rückfallebene) **und MiniMax H3 FL2VA int8 + 4-Step-Turbo-LoRA**
(Qualität, Ton) über den SwarmUI-Downloader installieren. Wan 2.2 14B und LTX nur bei Bedarf.

## Stufe 0: Installation und Probelauf (2026-12-19)
Installiert per `DoModelDownloadWS` (Typ `Stable-Diffusion` → Ordner `Video/`, Typ `LoRA` → `MiniMaxH3/`):
`Video/wan22_ti2v_5B_fp16`, `Video/minimax_h3_fl2va_pruned_int8_convrot`,
`MiniMaxH3/minimax_h3_fl2v_turbo_4step_v13_768p_comfyui_bf16`, `MiniMaxH3/minimax_h3_fl2v_turbo_8step_v12_768p_comfyui_bf16`.

Erkenntnisse:
- **Swarm entfernt Punkte im Dateinamen** (`wan2.2_…` → `wan22_…`, `v1.3` → `v13`). Modellnamen immer aus `ListModels` nehmen.
- Erster Lauf je Modell ist lang: Swarm schreibt Metadaten in die Datei (≈ 0,5 min/GB) und lädt Zusatzdateien nach
  (Wan: VAE 1,4 GB; H3: Qwen3-VL-Textencoder nvfp4 14,6 GB, Video-/Audio-VAE).
- Neue LoRAs kennt das ComfyUI-Backend erst nach `TriggerRefresh` („backend does not have that LoRA“) →
  das Videofenster muss vor dem ersten Lauf mit neuer LoRA einmal neu einlesen.
- LoRA nur fürs Videomodell: `<video> <lora:Ordner/name.safetensors>` am Ende des Prompts.
- Aufruf funktioniert wie geplant: Init Image + `initimagecreativity` 0 + `videomodel`, `videoresolution` = `Image`.
- **Wan 2.2 5B**, 480×864, 121 Bilder (5 s), 20 Steps: Sampling 11,5 s/Step ≈ 3,8 min, ganzer Lauf ≈ 5 min (warm).
  Figur bleibt stabil, Kamerafahrt und Handbewegung ok, aber **Farben driften** zum Ende deutlich heller/blasser.
- **MiniMax H3 FL2VA** int8 + Turbo-LoRA 4 Steps, CFG 1, 124 Bilder (5,2 s), mit Ton (AAC-Spur im mp4):
  - 480×864: erster Lauf 13,3 min (8,6 min Vorbereitung = Downloads), Generierung 4,7 min.
  - 544×960 warm: **4,3 min** gesamt = Textencoder ≈ 0,5 min + Modell-Init ≈ 1,2 min (jedes Mal, 20 GB werden
    dynamisch in den 12-GB-VRAM gestreamt) + 4 Steps à ≈ 37 s + VAE ≈ 0,5 min.
  - Qualität klar besser als Wan 5B: Farben stabil, Anime-Stil bleibt, folgt dem Prompt genau (Hand senken, lachen,
    hochschauen, Kamerabewegung). → **H3 als Standard**, Wan 5B als schnelle Alternative.
- Ansicht hier: Browser-Pane + `python -m http.server` (`publish\video-test\frames.html` zeigt 6 Einzelbilder).

## Bedienung
### Einstieg: pro Ergebnis „▶ Video“
Neben „✎ Bearbeiten“ und „Details“ in der Ergebnisliste. Das passt besser als ein fester Bereich im Hauptfenster,
weil das Video immer von einem fertigen Bild ausgeht (wie Inpaint/Erweitern).

Es öffnet ein kleines Fenster (PC: `Swarm\VideoWindow`, Tablet: `VideoPage`) mit:

| Feld | Inhalt |
|---|---|
| Bild | Vorschau des gewählten Ergebnisses (optional Endbild wählen, Stufe 2) |
| **Prompt** | Bewegung in Worten („she turns her head and smiles, hair moving in the wind, slow camera push-in“). Vorbelegt mit dem Bild-Prompt ohne Qualitäts-Tags; Schnellbausteine als Chips: Kamera (Zoom, Schwenk, Orbit), Wind/Haare, Blinzeln/Lächeln, Gehen |
| Negativ | ausgeklappt optional, Standard aus Modellvorlage |
| **Modell** | nur Videomodelle (Architektur `wan-*`, `ltx-video*`, `hunyuan-video*` …); bei Wan-2.2-14B wird das Low-Noise-Gegenstück automatisch als Swap gesucht |
| **Größe** | Stufen „480p / 720p“, Seitenverhältnis immer vom Bild (Breite/Höhe auf Vielfache von 16). Anzeige der echten Pixel |
| **Länge** | Sekunden-Regler (2–10 s); daraus Bilder = s × fps + 1 (Wan braucht 4n+1). fps aus Modellvorlage (Wan 2.1/14B: 16, Wan 2.2 5B: 24, LTX: 24) |
| Ton | nur bei Modellen mit Ton (H3): Ton an/aus; Feld „Geräusche/Musik“ und optional Sprache – wird als `overall_soundscape:` / `non_diegetic_music:` an den Prompt gehängt |
| Flüssiger | optional: Zwischenbilder ×2 (RIFE) |
| Schleife | optional: Boomerang |
| Seed | wie bei Bildern, „Variieren“ |

Darunter die geschätzte Laufzeit (aus letzten Läufen je Modell/Größe gemerkt) und „Erzeugen“ mit Fortschritt
(SwarmUI liefert Vorschau-Frames per WebSocket; Abbrechen = `InterruptAsync` wie bisher).

### Ergebnisse
- Videos landen in derselben Ergebnisliste, Kachel = erstes Bild mit ▶-Symbol und Dauer.
- Klick spielt ab: PC `MediaElement` in einem Betrachter (Schleife, Pause, Bild für Bild), Tablet `VideoView`/ExoPlayer.
- „Details“ zeigt Videomodell, Prompt, Länge, fps, Quellbild.
- „Letztes Bild als neues Startbild“ → Clip fortsetzen (manuelles Verlängern, bevor Stufe 3 kommt).
- Speichern/Teilen wie bei Bildern; lokale Kopie im Ergebnisordner, Aufräumen über „Liste leeren“.

## Technik
- `SwarmCore/VideoSettings.cs`: Prompt, Modell, Swap-Modell, Stufe (480p/720p), Sekunden, Interpolation, Boomerang,
  Format; gespeichert in `SwarmSettings.Video` (nicht im Profil – oder doch? siehe Fragen).
- `SwarmCore/VideoModels.cs`: Erkennung Videomodell über Architektur/Name, Vorlagen je Familie (fps, Frame-Raster 4n+1,
  Steps/CFG, Lightx2v-LoRA erkannt → 4–6 Steps, CFG 1), Swap-Paar High/Low finden.
- `SwarmCore/VideoRequest.cs`: baut die Parameter (`initimage` = Bild als Data-URL, `initimagecreativity` = 0,
  `videomodel`, `videoframes`, `videofps`, `videoresolution`, `videoformat` h264-mp4, Seed …) – testbar ohne Server.
- `SwarmClient.GenerateAsync` bleibt; Ergebnis-Erkennung um `.mp4/.webm/.webp` erweitern, Download wie bisher.
- `ResultStore`: Eintrag bekommt `Kind = Video`, Vorschaubild (erstes Frame) wird lokal erzeugt bzw. vom Quellbild
  übernommen; Sidecar mit Quellbild-Pfad.
- PC-Wiedergabe: `MediaElement` braucht Media Foundation. Auf Windows Server (diese VM) ist das ein optionales
  Feature → Fenstertest mit Ersatz (erstes Bild + Hinweis), echte Wiedergabe testet der Benutzer am Laptop.
- Tests: `--video-test` (Parameter je Modellfamilie, Frame-Rundung, Größen), Fenstertest `--uitest-video`, ein Labor-Lauf
  gegen den Server (kurzer 2-s-Clip 480p), sobald ein Modell installiert ist.

## Stufen
| Stufe | Inhalt | Aufwand |
|---|---|---|
| 0 | Modell am Server installieren (Benutzer oder ich nach Freigabe), Probelauf direkt in SwarmUI: geht „Init Image + Creativity 0 + Video Model“? Laufzeit messen | klein |
| 1 | PC: Knopf „▶ Video“, VideoWindow mit Prompt/Modell/Größe/Länge, **optionales Endbild aus der Ergebnisliste**, Ergebnis in der Liste, Abspielen | mittel |
| 2 | Tablet: VideoPage + Abspielen inkl. Endbild; Bewegungs-Chips, Interpolation | mittel |
| 3 | Lange Einstellungen über 15 s: Abschnitte mit eigenem Prompt (SwarmUI `videocontextlength`/`…overlap` bzw. `videoextend*`), Regeln aus dem Reddit-Beitrag: jeder Abschnitt wiederholt die volle Figurbeschreibung, beginnt mit dem Ende des vorigen, endet in ruhigem Zustand; was erreicht wird, muss vorher schon sichtbar sein | mittel |
| 4 (Idee) | Bewegung aus Pose Studio: zwei Posen (Start/Ende) rendern → Start- und Endbild generieren → Video dazwischen (Details unten) | größer |

### Start- und Endbild aus Pose Studio (Benutzerwunsch 2026-12-19)
H3 FL2VA kann erstes + letztes Bild (`videoendimage`). Mit Pose Studio lässt sich das Endbild gezielt bauen:
Figur in Startpose → Bild 1, Figur in Endpose (gleiche Kamera, Kulisse, Licht) → Bild 2, Video bewegt dazwischen.

Knackpunkt ist die **Gleichheit der beiden Bilder**: Zwei normal generierte Bilder unterscheiden sich in Kleidung,
Frisur, Schmuck, Hintergrund (Beispiel: zwei Ergebnisse vom 18.12. mit gleichem Prompt – anderer Kimono, anderer
Kopfschmuck, anderer Schirm). Das Video würde dann morphen. Wege, das Endbild nah am Startbild zu halten:
1. **Endbild aus dem Startbild ableiten**: Startbild als Init Image, Endpose als ControlNet (Linien/Tiefe),
   mittlere Creativity, gleicher Seed/Prompt/Charakter. Hintergrund bleibt weitgehend.
2. **Nur die Figur neu zeichnen** (Inpaint mit Figurmaske aus der Endpose-Render, die Pose Studio ohnehin hat):
   Hintergrund pixelgleich, nur der Körper ändert sich.
3. Charakter-Konsistenz zusätzlich über Charakter/LoRAs/Character Sheet wie bisher.
Ablauf im Programm: im Hauptfenster „Endpose“ merken (zweite Pose je Figur, wie eine Vorlage) → im SwarmUI-Fenster
„Start + Ende erzeugen“ → beide Bilder in der Liste als Paar → „▶ Video“ nimmt das Paar automatisch.
#### Machbarkeitstest (2026-12-19)
Testmodus `PoseStudio.exe --endpose-render <ordner> [Startpose] [Endpose]` rendert Zimmer-Kulisse + Anime-Figur in
zwei Posen mit gleicher Kamera (je Pose Init-Bild, `anima_3dpose`-ControlNet-Bild, transparente Figur).
Test: „Hände hinter dem Rücken“ → „Winken“, Anima tanemoanima_v30, 832×1216, Seed 4242, ControlNet anima_3dpose_6200 1.0.

| Endbild | Ergebnis Bild | Video H3 (544×800, 5 s, 4 Steps, ≈ 4 min) |
|---|---|---|
| unabhängig (eigene 3D-Szene, gleicher Seed) | Pose richtig, aber anderer Hintergrund (Sofa), lange Ärmel | **Sprung/Morph** bei ≈ 1 s: Sofa taucht auf, Ärmel wachsen |
| Weg 1: Startbild als Init + Endpose-ControlNet, Creativity 0,55/0,7 | Startbild setzt sich durch: Pose kaum geändert bzw. falsch (Hand im Haar) | nicht verwendet |
| **Weg 2: Inpaint** – Maske = Start- ∪ Endfigur (+20 px), in der Maske die 3D-Endpose, Creativity 0,84, Endpose-ControlNet | Hintergrund und Kleidung gleich, Arm oben; Hand etwas undeutlich (verschmilzt mit Fensterrahmen) | **sauber, kein Morph**: Hände kommen hinter dem Rücken hervor, winkt; Endpose aber schon nach ≈ 1,7 s erreicht, danach 3 s Stillstand |
| ohne Endbild, nur Bewegungs-Prompt | – | lebendiger (winkt durchgehend), aber Endpose nicht steuerbar und Artefakt (Hand färbt sich rot) |

Folgerungen:
- **Weg 2 (Inpaint der Figur) ist der richtige Weg** – Pose Studio hat dafür alles (Figurmasken, 3D-Endpose, Inpaint).
- Qualität des Endbilds entscheidet (Hände!): Endbild mit Hand-/Gesichts-Refiner nachbessern, Maske großzügig.
- Dauer zur Bewegung passend wählen (eine Geste ≈ 2–3 s) oder im Prompt beschreiben, was danach passiert
  („keeps waving“, „holds the pose and smiles“) – sonst früher Stillstand. Kurze Clips sind auch schneller.
- Unabhängig generierte Endbilder nie automatisch als Paar anbieten (Warnhinweis bei Endbild aus der Liste).

## Entscheidungen (2026-12-19)
- Bedienung wie vorgeschlagen: Knopf „▶ Video“ je Ergebnis + eigenes Fenster.
- **PC zuerst**, Tablet erst, wenn der PC läuft.
- Modelle: Wan 2.2 TI2V 5B und MiniMax H3 (aus einem Reddit-Beitrag des Benutzers, dort per tela auf einer 3060).

## Offene Entscheidungen
1. ~~Wer installiert die Modelle~~ – erledigt (Claude über den SwarmUI-Downloader).
2. Video-Einstellungen sind vorerst **global** (nicht im Profil) – vom Benutzer noch zu bestätigen.
