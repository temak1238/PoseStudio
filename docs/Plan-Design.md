# Plan: Design-Erneuerung (alle drei Apps)

Stand: 2026-12-12 · Posier-App, Swarm-App und Windows-Hauptfenster umgebaut (0.23.12, noch nicht veröffentlicht)

Ziel: Windows-Programm, Tablet-App „Pose Studio Posieren“ und Tablet-App „Pose Studio Swarm“ bekommen dieselbe
Design-Sprache – modern, klare Struktur, gleiche Bausteine auf PC und Tablet.

Mockup: https://claude.ai/artifact/QQeDtrQx4rZEoBCd3PYFqY (Zeichenflächen: Windows – Hauptfenster,
Tablet – Querformat, Tablet – Hochformat, Stil und Bausteine; Windows und Tablet quer über „Play“ bedienbar).

## Stil

| Rolle | Wert |
|---|---|
| Grund | `#0F1115` |
| Fläche (Panels) | `#161920` |
| Feld (Knöpfe, Eingaben) | `#1E222B` |
| Linie | `#2A2F3A` (Rahmen `#2E3442`) |
| Text | `#E8EAF0` |
| Gedämpft | `#9AA3B2` |
| Akzent – nur Aktionen und aktive Zustände | `#3D6FF2` (aktive Kachel `#22314F` mit Text `#DCE6FF`) |
| Auswahl in der 3D-Ansicht | Orange `#FF8C1A` (wie bisher) |

- Schrift: Inter. Bereichstitel 20 Halbfett, Bedienelemente 13 (PC) bzw. 15 (Tablet), Abschnittsüberschriften
  12 in Großbuchstaben, gedämpfte Hinweise 12.
- Größen: Bedienelemente am PC 36 px hoch, am Tablet 44–56 px; Regler-Griffe 20 px (PC) bzw. 28 px (Tablet).
- Bausteine: Hauptknopf (Akzent), Zweitknopf (Feld + Rahmen), Textknopf, Symbolknopf; Umschalter (Segmente);
  Chips (aktiv/Filter/Figur mit Farbpunkt); Regler mit Wertanzeige; einklappbare Abschnitte (▾ offen / ▸ zu).
- Hell-Variante: noch zu zeichnen (das Windows-Programm hat heute Hell/Dunkel).

## Windows – Hauptfenster

- Kopfleiste: Logo + Szenenname, Rückgängig/Wiederholen, Darstellung als Umschalter (Normal, Cel-Shading,
  2D flach, Strich), „Vorlagen“, „SwarmUI“, „Exportieren“ als Hauptknopf.
- Navigationsleiste links: Pose, Figur, Kleidung, Haare, Szene, Kamera, Ausgabe; daneben das Panel des Bereichs
  (z. B. Pose: Vorlagensuche, Kategorie-Chips inkl. ★ Eigene, Vorschau-Kacheln, „Ganze Pose“, Hände, Objekt).
- Mitte: 3D-Ansicht im Exportformat mit schwebenden Elementen – Figuren-Chips oben links (+ Figur),
  Format oben rechts, Kameraleiste unten (Vorne, 3/4, Seite, Hinten, Oben, Brennweite, Ganz).
- Inspektor rechts für das gewählte Teil (Pfad „Bein links ›“, Regler, Zurücksetzen, Spiegeln, Bedienhinweis).
  **Einklappbar:** Knopf › oben im Inspektor; eingeklappt bleibt eine 48 px breite Leiste mit dem orangen
  Auswahlpunkt und dem Namen senkrecht, ‹ klappt wieder auf.
- Statusleiste unten: Auswahl, Kollision, OpenGL-Zeit.
- SwarmUI-Fenster bekommt dieselben Farben, Knöpfe, Abschnitte und Chips. Seit 0.23.9–0.23.11 hat der Abschnitt
  „Nachbessern“ zusätzlich: Steps/CFG (0 = wie das Bild), „In Kacheln nachbessern“ (gegen Raster, Standard an) und
  „Turbo-Modelle mit wenigen Schritten nachbessern“ (Standard aus) – beides als Schalter mit Erklärung in den
  neuen Abschnitt „Nachbessern“ übernehmen, Tooltips beibehalten.

## Tablet – Pose Studio Posieren

- Kopfleiste: Vorlagen-Chip mit ‹ › (Name antippen = Vorlagenliste), Rückgängig/Wiederholen, Darstellung als
  Umschalter, Kollision mit Statuspunkt, „Speichern“ als Hauptknopf, Menü ⋯.
- Querformat: Bedienfeld rechts mit den Reitern Pose, Figur, Haare, Szene als Kacheln (Symbol + Text).
  **Einklappbar** über einen Griff, der links aus dem Bedienfeld absteht, senkrecht mittig – in beiden Zuständen
  an **derselben Stelle** (nur der Pfeil wechselt › / ‹). Eingeklappt bleibt eine 72 px breite Leiste mit den vier
  Reiter-Symbolen.
- Hochformat: Ansicht oben, Bedienfeld unten mit Griffleiste und Reitern; Inhalte zweispaltig.
- In der Ansicht: Figuren-Chips oben links (+ Figur), Kameraleiste unten.
- Abschnitte innerhalb der Reiter einklappbar (wie heute, im neuen Stil).

## Tablet – Pose Studio Swarm (.NET MAUI)

- Vor dem Umbau: eigene Zeichenfläche im Mockup ergänzen und abstimmen – mit den aktuellen Bereichen der App
  (Prompt, LoRAs, Init-Bild/Vorlage, ControlNet, Ergebnisse, Nachbessern inkl. der Schalter „In Kacheln
  nachbessern“ und „Turbo-Modelle mit wenigen Schritten“ aus 0.23.10/0.23.11).
- Gleiche Farben, Schrift, Bausteine und Kopfleisten-Aufbau wie die Posier-App; technisch über MAUI-Styles
  und Ressourcen statt Android-Views.

## Reihenfolge

1. Mockup um die Swarm-App ergänzen (und ggf. Hell-Variante).
2. Posier-App (Tablet) umbauen.
3. Swarm-App (Tablet) umbauen.
4. Windows-Programm: Hauptfenster, dann SwarmUI-Fenster und übrige Fenster.
   Vorher `git log` prüfen: Am Swarm-Teil (SwarmWindow, Tablet-MainPage, SwarmCore) arbeiten andere Sitzungen
   parallel – deren neue Schalter und Optionen in den Umbau übernehmen, nichts zurückdrehen.
5. Nach jedem Schritt Test auf dem Gerät bzw. Fenstertests (inkl. `--turbo-test` für das Nachbessern), dann
   Release mit der nächsten freien Version (zuletzt vergeben: 0.23.11).

## Danach besprechen

- https://github.com/ertyased/comfyui-anima-studio – nach dem Design-Umbau mit dem Benutzer besprechen
  (noch nicht angesehen, keine Arbeit daran vor dem Gespräch).
