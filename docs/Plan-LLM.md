# Plan: Sprachmodell-Anbindung (Prompts verbessern, Bild → Prompt)

Stand: 2026-12-24. Entscheidungen: OpenAI-API zuerst, Ollama später (Karte im Server hat nur 12 GB, die braucht SwarmUI);
beide Anbindungen von Anfang an einstellbar; PC und Tablet zusammen; Start mit „Prompt verbessern“.

## Grundlage

- Eine Schnittstelle für beide: `POST {adresse}/chat/completions` und `GET {adresse}/models` (OpenAI, Ollama, LM Studio, llama.cpp).
- Kern in `PoseStudio.SwarmCore` (`LlmClient`, `PromptAssist`), Oberfläche je Programm.
- OpenAI: feste Adresse, API-Schlüssel nötig (Abrechnung über platform.openai.com, unabhängig vom ChatGPT-Abo).
- Lokal: Adresse frei, Schlüssel nicht nötig. Nach der Antwort wird das Modell aus dem Grafikspeicher entladen (Ollama).
- Der Schlüssel steht nie in `settings.json`, in Profilen oder in der Tablet-Sicherung: PC = DPAPI-Datei im Benutzerprofil, Tablet = SecureStorage.

## Stufe 1: Prompt verbessern

Knopf „✨ Verbessern …“ am Prompt. Aufgaben: ergänzen und ordnen, Tags → Beschreibung, Beschreibung → Tags, Widersprüche entfernen,
eigene Anweisung (auch deutsch). Ergebnis neben dem alten Prompt, übernommen wird erst per Klick; „Vorheriger Prompt“ macht es rückgängig.

- **Geschützt:** `<lora:…>` und andere `<…>`, Gewichtungen `(tag:1.2)`, `@künstler` und LoRA-Trigger werden durch Platzhalter `[[n]]` ersetzt und
  danach unverändert eingesetzt; fehlende werden wieder eingefügt. Ab `<segment:…>`/`<region:…>` bleibt der Rest unberührt.
- **Kontext:** Charakter, Stil und die Bedeutung der Gewichtungen gehen zum Lesen mit, damit nichts doppelt oder widersprüchlich wird.
- **Tag-Prüfung:** neue Tags gegen die Danbooru-Liste; Aliase werden ersetzt, unbekannte angezeigt und per Klick entfernt.
- **Zielformat nach Modellfamilie:** SDXL/Illustrious = Tags, Anima = Tags + kurze Beschreibung, andere = Beschreibung.
- **Pose:** kommt sie aus der Szene (Init Image/ControlNet), soll das Modell keine Pose oder Kamera dazuerfinden.

- **Sprache:** Deutsch und Englisch dürfen gemischt sein, das Ergebnis ist englisch – auch in Gewichtungen (`(rotes Kleid:1.2)` → `(red dress:1.2)`).
  Eigene Aufgabe „Nur ins Englische übersetzen“ lässt alles andere stehen. Bleibt ein Tag mit Umlaut übrig, wird er markiert.

## Stufe 2: Bild → Prompt

Gleiches Fenster, zweiter Reiter; Knöpfe am Prompt und an den Ergebnissen. Quelle: Datei, Zwischenablage, Ziehen, Ergebnis (Tablet: Galerie/Dateien, Ergebnis).
Teile zum Ankreuzen (Stil und Pose anfangs aus: kommen aus Modell/LoRA bzw. Szene), Form wählbar, ersetzen oder anhängen.
Bild als JPEG, höchstens 1024 px, ohne Metadaten. Tags, die schon im Charakter- oder Stilfeld stehen, fallen weg.

## Später

3. Ollama im Alltag erproben, sobald stärkere Hardware da ist.
4. Optional: WD14-Tagger für Bilder. Prompts je Figur und Negativ-Prompt mit verbessern.
