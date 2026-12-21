# Anima-ControlNets und -LoRAs für 2.9B/3.8B-Modelle

Normale Anima-Modelle haben 28 Transformer-Blöcke. Vertiefte Varianten haben mehr, zum Beispiel
„Anima-Gem-2.9B“ mit 40 Blöcken oder „Flat Delta Mix 3.8B“ mit 52 Blöcken. Zusätzliche Blöcke sind zwischen die
ursprünglichen eingeschoben.

ControlNets (LLLite) und LoRAs werden in ComfyUI über die **Blocknummer im Namen** zugeordnet. Auf einem
40- oder 52-Block-Modell landen sie deshalb an verschobenen Blöcken. Sie wirken dann kaum, und es gibt keine
Fehlermeldung.

`Convert-AnimaBlocks.ps1` legt Kopien an, in denen jede Blocknummer wieder auf ihren ursprünglichen Block zeigt.
Dabei wird nur der Kopfteil der Datei neu geschrieben, die Gewichte bleiben unverändert. Ein Symlink reicht
deshalb nicht. Die Kopien sind genauso groß wie die Originale und heißen so:

- `<name>-2.9B.safetensors` für Modelle mit 40 Blöcken
- `<name>-3.8B.safetensors` für Modelle mit 52 Blöcken

Nebendateien wie `<name>.preview.jpeg` und `<name>.cm-info.json` werden mitkopiert. Der Titel in den Metadaten bekommt den
Zusatz „(2.9B)“ bzw. „(3.8B)“, damit die Kopie in SwarmUI vom Original zu unterscheiden ist. Die Originale bleiben unverändert.

## Verwendung (direkt auf dem SwarmUI-Server)

Das Skript läuft mit Windows PowerShell 5.1 und mit PowerShell 7.

```powershell
# einzelne LoRA für beide Modellgrößen
.\Convert-AnimaBlocks.ps1 'W:\AI\SwarmUI\Models\Lora\Anima-Styles\FauxRetro Anima V1.safetensors'

# alle ControlNets, nur für 2.9B
.\Convert-AnimaBlocks.ps1 W:\AI\SwarmUI\Models\ControlNet -Target 2.9B

# nur anzeigen, was entstehen würde (mit Gesamtgröße)
.\Convert-AnimaBlocks.ps1 W:\AI\SwarmUI\Models\Lora\Anima-Styles -WhatIf

# Blockzahl von Modellen, LoRAs und ControlNets anzeigen
.\Convert-AnimaBlocks.ps1 W:\AI\SwarmUI\Models\StableDiffusion -Recurse -Info
```

Falls Windows das Skript blockiert, entweder vorher `Unblock-File .\Convert-AnimaBlocks.ps1` ausführen oder das
Skript mit `powershell -ExecutionPolicy Bypass -File .\Convert-AnimaBlocks.ps1 …` starten.

Weitere Schalter:

- `-Recurse` durchsucht auch Unterordner.
- `-Force` überschreibt vorhandene Kopien, zum Beispiel nach einer neuen Skriptversion.

Das Skript bearbeitet nur Dateien mit genau 28 Anima-Blöcken. Illustrious-/SDXL-LoRAs, bereits umgebaute Kopien und
Checkpoints überspringt es.

Danach in SwarmUI die Modellliste aktualisieren (Refresh).

## Zuordnung

Die Tabelle stammt aus [ComfyUI-Anima52-LoRAPatch](https://github.com/bestluner-create/ComfyUI-Anima52-LoRAPatch)
(`anima52_maps.py`). Original-Block 0–27 wird zu:

| Modell | neue Blocknummern |
|---|---|
| 40 Blöcke (2.9B) | 0 1 3 4 6 7 9 10 12 13 15 16 18 19 20 22 23 25 26 28 29 31 32 34 35 37 38 39 |
| 52 Blöcke (3.8B) | 0 1 4 5 8 9 12 13 16 17 20 21 24 25 26 29 30 33 34 37 38 41 42 45 46 49 50 51 |

Die eingeschobenen Blöcke bekommen keine Steuerung und keine LoRA-Gewichte. Getestet am 2026-12-21 mit
`anima_3dpose_6200` auf Anima-Gem-2.9B-v3 und Flat Delta Mix 3.8B sowie mit der LoRA „FauxRetro Anima V1“:
Mit den Originalen kommen Pose und Stil kaum durch, mit den Kopien vergleichbar wie auf 28-Block-Modellen.
