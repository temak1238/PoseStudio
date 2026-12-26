namespace PoseStudio.Render;

/// <summary>GLSL-ES-3.00-Shader. Licht wie im Windows-Programm (Umgebung, Hauptlicht, Aufhell- und Kantenlicht, Glanz),
/// aber je Pixel und mit echter Schattenkarte; Cel-Shading, 2D-flach und Strichzeichnung; Konturen als aufgeblähte Rückseiten.</summary>
internal static class Shaders
{
    /// <summary>Figur, Kontur und Schattenkarte (Kontur: uExtrude &gt; 0).</summary>
    public const string FigureVs = """
        #version 300 es
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aNrm;
        uniform mat4 uModel;
        uniform mat3 uNormalMat;
        uniform mat4 uViewProj;
        uniform float uExtrude;     // Kontur: Breite je Meter Abstand
        uniform vec3 uCamPos;
        uniform vec3 uLook;
        out vec3 vWorld;
        out vec3 vNrm;
        void main() {
            vec4 w = uModel * vec4(aPos, 1.0);
            vec3 n = normalize(uNormalMat * aNrm);
            if (uExtrude > 0.0) {
                float d = max(0.1, dot(w.xyz - uCamPos, uLook));
                w.xyz += n * (d * uExtrude);
            }
            vWorld = w.xyz;
            vNrm = n;
            gl_Position = uViewProj * w;
        }
        """;

    public const string FigureFs = """
        #version 300 es
        precision highp float;
        precision highp sampler2DShadow;
        in vec3 vWorld;
        in vec3 vNrm;
        uniform vec3 uColor;
        uniform float uSpec;          // Glanz 0..1
        uniform float uSpecPower;     // Glanzschärfe (WPF: 40, ControlNet-Pose: 22)
        uniform int uMode;            // 0 normal, 1 Cel, 2 flach, 3 Tinte (Kontur)
        uniform vec3 uFigTint;        // Tageszeit in der flachen Darstellung
        uniform float uKeyOn;         // 0 = Sonne weg, Mond noch nicht da: alles im Schatten
        uniform float uToonShadow;    // Helligkeit der Schattenstufe
        uniform vec3 uFormDir;        // Cel: Formlicht relativ zur Kamera (oben links vorne)
        uniform float uForm;          // Cel: Stärke des Formschattens, 0 = aus
        uniform vec4 uFace;           // Kopfmitte und Radius: Gesicht ohne Formschatten
        uniform vec3 uAmb;
        uniform vec3 uKeyDir;  uniform vec3 uKeyCol;     // Richtung ZUM Licht
        uniform vec3 uFillDir; uniform vec3 uFillCol;
        uniform vec3 uRimDir;  uniform vec3 uRimCol;
        uniform vec3 uCamPos;
        uniform sampler2DShadow uShadowMap;
        uniform mat4 uLightVP;
        uniform float uShadowOn;      // 0 = keine Schatten
        uniform float uShadowStrength;
        uniform float uShadowTexel;   // Weltmaß einer Kartenzelle
        uniform int uShadowRadius;
        out vec4 fragColor;

        float lit(vec3 n) {
            if (uShadowOn < 0.5) return 1.0;
            // „Normal Offset“: Prüfpunkt entlang der Normale nach außen, damit Flächen sich nicht selbst verschatten
            float ndl = dot(n, uKeyDir);
            vec3 p = vWorld + n * (uShadowTexel * (float(uShadowRadius) + 2.5) + 0.004);
            vec4 lp = uLightVP * vec4(p, 1.0);
            vec3 c = lp.xyz / lp.w * 0.5 + 0.5;
            if (c.x < 0.0 || c.x > 1.0 || c.y < 0.0 || c.y > 1.0 || c.z > 1.0) return 1.0;
            float sum = 0.0, cnt = 0.0;
            vec2 ts = vec2(1.0) / vec2(textureSize(uShadowMap, 0));
            for (int y = -uShadowRadius; y <= uShadowRadius; y++)
                for (int x = -uShadowRadius; x <= uShadowRadius; x++) {
                    sum += texture(uShadowMap, vec3(c.xy + vec2(x, y) * ts, c.z - 0.0015));
                    cnt += 1.0;
                }
            float fade = clamp((ndl - 0.08) / 0.22, 0.0, 1.0); // streifendes Licht: sanft ausblenden
            return mix(1.0, sum / cnt, fade);
        }

        void main() {
            if (uMode == 3) { fragColor = vec4(uColor, 1.0); return; }
            vec3 n = normalize(vNrm);
            if (!gl_FrontFacing) n = -n;
            float ndl = dot(n, uKeyDir);
            float shadow = 1.0 - lit(n);                 // 0 = beleuchtet, 1 = im Schatten
            if (uMode == 2) { fragColor = vec4(uColor * uFigTint, 1.0); return; }
            if (uMode == 1) {
                // zwei Stufen: Schatten, wenn die Fläche vom Licht weg zeigt oder verdeckt ist
                bool dark = uKeyOn < 0.5 || ndl < 0.08 || shadow * uShadowStrength > 0.5;
                vec3 sh = uColor * vec3(uToonShadow, uToonShadow * 0.9, uToonShadow * 0.97);
                vec3 col = uColor;
                if (uForm > 0.0) { // Zwischenstufe: Körperformen bleiben auch bei Licht von vorne lesbar
                    float f = dot(n, uFormDir), w = fwidth(f) * 0.75 + 0.004;
                    float form = (1.0 - smoothstep(0.35 - w, 0.35 + w, f)) * uForm * smoothstep(uFace.w, uFace.w * 1.25, distance(vWorld, uFace.xyz));
                    col = mix(col, sh, form * 0.60);
                }
                fragColor = vec4((dark ? sh : col) * uFigTint, 1.0);
                return;
            }
            float key = max(ndl, 0.0) * (1.0 - shadow * uShadowStrength);
            vec3 diff = uAmb + uKeyCol * key + uFillCol * max(dot(n, uFillDir), 0.0) + uRimCol * max(dot(n, uRimDir), 0.0);
            vec3 v = normalize(uCamPos - vWorld);
            float spec = 0.0;
            if (ndl > 0.0) spec += pow(max(dot(n, normalize(uKeyDir + v)), 0.0), uSpecPower) * length(uKeyCol) / 1.732 * (1.0 - shadow * uShadowStrength);
            spec += pow(max(dot(n, normalize(uFillDir + v)), 0.0), uSpecPower) * length(uFillCol) / 1.732;
            fragColor = vec4(uColor * diff + vec3(uSpec * spec), 1.0);
        }
        """;

    /// <summary>Schattenkarte: nur Tiefe.</summary>
    public const string DepthFs = """
        #version 300 es
        precision mediump float;
        void main() { }
        """;

    /// <summary>Boden: Fliesenraster, Beleuchtung von oben, Schatten der Figuren und weicher Kontaktschatten.</summary>
    public const string FloorVs = """
        #version 300 es
        layout(location = 0) in vec3 aPos;
        uniform mat4 uViewProj;
        out vec3 vWorld;
        void main() { vWorld = aPos; gl_Position = uViewProj * vec4(aPos, 1.0); }
        """;

    public const string FloorFs = """
        #version 300 es
        precision highp float;
        precision highp sampler2DShadow;
        in vec3 vWorld;
        uniform vec3 uFloorCol;
        uniform vec3 uLineCol;
        uniform float uGrid;         // 1 = Raster zeichnen
        uniform vec3 uAmb;
        uniform vec3 uKeyDir;  uniform vec3 uKeyCol;
        uniform vec3 uFillDir; uniform vec3 uFillCol;
        uniform vec3 uRimDir;  uniform vec3 uRimCol;
        uniform sampler2DShadow uShadowMap;
        uniform mat4 uLightVP;
        uniform float uShadowOn;
        uniform float uShadowStrength;
        uniform int uShadowRadius;
        uniform float uShadowSpread;  // Abstand der Proben in Kartenzellen (Weichheit)
        uniform int uBlobCount;
        uniform vec2 uBlobs[8];
        uniform float uBlobOpacity;
        uniform float uAlphaOut;     // 1 = nur Schatten als Deckung ausgeben (durchsichtiger Hintergrund ohne Boden)
        out vec4 fragColor;
        void main() {
            vec3 col = uFloorCol;
            if (uGrid > 0.5) {
                vec2 t = fract(vWorld.xz / 0.5);
                vec2 d = min(t, 1.0 - t) * 0.5;               // Abstand zur Fuge in Metern
                float w = fwidth(vWorld.x) + fwidth(vWorld.z);
                float line = (1.0 - smoothstep(0.0035, 0.0035 + w, min(d.x, d.y))) * (1.0 - 0.7 * smoothstep(0.02, 0.1, w));
                col = mix(col, uLineCol, line);
            }
            vec3 n = vec3(0.0, 1.0, 0.0);
            vec3 light = uAmb + uKeyCol * max(dot(n, uKeyDir), 0.0) + uFillCol * max(dot(n, uFillDir), 0.0) + uRimCol * max(dot(n, uRimDir), 0.0);
            // ohne Boden: nur Schatten (wird mit dem Hintergrund multipliziert)
            col = uGrid > 0.5 ? col * light : vec3(1.0);
            float shade = 0.0;
            if (uShadowOn > 0.5) {
                vec4 lp = uLightVP * vec4(vWorld, 1.0);
                vec3 c = lp.xyz / lp.w * 0.5 + 0.5;
                if (c.x > 0.0 && c.x < 1.0 && c.y > 0.0 && c.y < 1.0 && c.z <= 1.0) {
                    vec2 ts = vec2(1.0) / vec2(textureSize(uShadowMap, 0));
                    float sum = 0.0, cnt = 0.0;
                    for (int y = -uShadowRadius; y <= uShadowRadius; y++)
                        for (int x = -uShadowRadius; x <= uShadowRadius; x++) {
                            sum += texture(uShadowMap, vec3(c.xy + vec2(x, y) * ts * uShadowSpread, c.z - 0.002));
                            cnt += 1.0;
                        }
                    shade = (1.0 - sum / cnt) * uShadowStrength;
                }
            }
            // Kontaktschatten unter jeder Figur (Radius 0,45 m)
            float blob = 0.0;
            for (int i = 0; i < uBlobCount; i++) {
                float r = length(vWorld.xz - uBlobs[i]) / 0.45;
                float a = r < 0.55 ? mix(0.4392, 0.1882, r / 0.55) : r < 1.0 ? mix(0.1882, 0.0, (r - 0.55) / 0.45) : 0.0;
                blob = max(blob, a * uBlobOpacity);
            }
            if (uAlphaOut > 0.5) { fragColor = vec4(0.0, 0.0, 0.0, 1.0 - (1.0 - shade) * (1.0 - blob)); return; }
            col *= (1.0 - shade) * (1.0 - blob);
            fragColor = vec4(col, 1.0);
        }
        """;

    /// <summary>Kulissen: Muster je Oberflächenart (SetSurface, berechnet statt Bilder), diffus beleuchtet mit etwas Eigenleuchten,
    /// Schatten der Figuren über die Schattenkarte, Kontaktschatten auf waagrechten Flächen, Dunst zur Ferne.</summary>
    public const string SetVs = """
        #version 300 es
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aNrm;
        layout(location = 2) in vec2 aUv;
        uniform mat4 uViewProj;
        out vec3 vWorld;
        out vec3 vNrm;
        out vec2 vUv;
        void main() { vWorld = aPos; vNrm = aNrm; vUv = aUv; gl_Position = uViewProj * vec4(aPos, 1.0); }
        """;

    public const string SetFs = """
        #version 300 es
        precision highp float;
        precision highp int;
        precision highp sampler2DShadow;
        in vec3 vWorld;
        in vec3 vNrm;
        in vec2 vUv;
        uniform int uKind;
        uniform vec3 uColor;
        uniform vec3 uColor2;
        uniform float uSeed;
        uniform float uSpot;
        uniform float uProp;
        uniform vec4 uWall;         // Wand, an der das Teil hängt (Normale, Abstand); 0 = keine
        uniform vec3 uCamPos;
        uniform vec3 uLook;
        uniform float uFigDist;     // Abstand Kamera–Figur in Blickrichtung
        uniform vec3 uTint;
        uniform float uEve;          // Anteil Abend
        uniform float uNight;        // Anteil Nacht
        uniform float uLamps;        // Lampen an
        vec3 tm(vec3 d, vec3 e, vec3 n) { return mix(mix(d, e, uEve), n, uNight); }
        uniform vec3 uFogCol;
        uniform float uFogDist;     // 0 = kein Dunst
        uniform vec3 uSkyTop;
        uniform vec4 uWin;          // Fenster x0, x1, y0, y1
        uniform float uWinZ;
        uniform float uWinOn;
        uniform vec3 uAmb;
        uniform vec3 uKeyDir;  uniform vec3 uKeyCol;
        uniform vec3 uFillDir; uniform vec3 uFillCol;
        uniform vec3 uRimDir;  uniform vec3 uRimCol;
        uniform sampler2DShadow uShadowMap;
        uniform mat4 uLightVP;
        uniform float uShadowOn;
        uniform float uShadowStrength;
        uniform float uShadowSpread;
        uniform int uBlobCount;
        uniform vec2 uBlobs[8];
        uniform float uBlobOpacity;
        out vec4 fragColor;

        float hash(vec2 p) {
            uvec2 q = uvec2(ivec2(floor(p)) + ivec2(32768));
            uint h = q.x * 374761393u + q.y * 668265263u; h = (h ^ (h >> 13)) * 1274126177u;
            return float((h ^ (h >> 16)) & 0xffffffu) / 16777215.0;
        }
        float noise(vec2 p) {
            vec2 i = floor(p), f = fract(p); f = f * f * (3.0 - 2.0 * f);
            return mix(mix(hash(i), hash(i + vec2(1, 0)), f.x), mix(hash(i + vec2(0, 1)), hash(i + vec2(1, 1)), f.x), f.y);
        }
        float fbm(vec2 p) { float s = 0.0, a = 0.5; for (int i = 0; i < 4; i++) { s += a * noise(p); p = p * 2.03 + vec2(17.3, 9.1); a *= 0.5; } return s / 0.9375; }
        // Anteil einer Linie (Breite w) am Rasterrand, kantengeglättet
        float gridLine(float x, float size, float w) {
            float d = abs(fract(x / size + 0.5) - 0.5) * size, f = max(fwidth(x), 1e-5);
            return (1.0 - smoothstep(w * 0.5 - f * 0.5, w * 0.5 + f * 0.5, d)) * clamp(w / f * 1.5, 0.0, 1.0);
        }
        float box(vec2 p, vec2 a, vec2 b) { // 1 innerhalb des Rechtecks
            vec2 f = max(fwidth(p), vec2(1e-5)); vec2 q = smoothstep(a - f * 0.5, a + f * 0.5, p) * (1.0 - smoothstep(b - f * 0.5, b + f * 0.5, p)); return q.x * q.y;
        }
        // Höhenfeld-Neigung aus Rauschen (Wellen, Rippel)
        vec2 slope(vec2 p) { const float e = 0.15; float c = fbm(p); return vec2(fbm(p + vec2(e, 0)) - c, fbm(p + vec2(0, e)) - c) / e; }

        vec3 wood(vec2 p, vec3 a, vec3 b, float fine) { // Maserung längs x
            float g = fbm(vec2(p.x * 1.3, p.y * 22.0)), r = sin((p.y + 0.05 * noise(p * vec2(1.1, 5.0))) * 90.0 + 6.0 * noise(vec2(p.x * 0.8, p.y * 4.0)));
            return mix(a, b, clamp(0.55 * g + 0.16 * r * fine + 0.08, 0.0, 1.0));
        }

        vec3 facade(vec2 p, float dist, out float glow) {
            glow = 0.0;
            vec3 c = uColor * (0.94 + 0.10 * fbm(p * 1.7 + uSeed));
            float brick = step(0.62, fract(uSeed * 0.37));
            if (brick > 0.5) {
                float row = floor(p.y / 0.085); vec2 q = vec2(p.x + mod(row, 2.0) * 0.125, p.y);
                c *= 0.88 + 0.22 * hash(vec2(floor(q.x / 0.25), row)); float j = max(gridLine(q.x, 0.25, 0.014), gridLine(q.y, 0.085, 0.014));
                c = mix(c, vec3(0.72, 0.68, 0.62), j * 0.55 * clamp(1.4 - dist / 26.0, 0.0, 1.0));
            }
            float cell, lit, refl = clamp(0.35 + 0.5 * fbm(p * 0.5 + 3.0), 0.0, 1.0);
            vec3 sky = mix(uFogCol, uSkyTop, 0.45);
            if (p.y < 3.3) { // Erdgeschoss: Läden und Haustüren
                float bay = 2.4, bx = floor(p.x / bay); vec2 q = vec2(p.x - bx * bay, p.y); cell = hash(vec2(bx, uSeed));
                vec3 trim = mix(vec3(0.16, 0.20, 0.22), vec3(0.42, 0.22, 0.16), step(0.5, hash(vec2(uSeed, 4.0))));
                c = mix(c * 0.82, trim, box(q, vec2(0.12, 0.0), vec2(2.28, 2.95)));
                if (cell < 0.3) { // Tür
                    c = mix(c, trim * 1.5, box(q, vec2(0.72, 0.0), vec2(1.68, 2.35))); vec3 gl = mix(vec3(0.10, 0.12, 0.14), sky, refl * 0.5);
                    float w = box(q, vec2(0.88, 1.0), vec2(1.52, 2.15)); c = mix(c, gl, w); glow = w * 0.8; c = mix(c, vec3(0.8, 0.7, 0.45), box(q, vec2(1.54, 0.98), vec2(1.58, 1.12)));
                } else {
                    float w = box(q, vec2(0.24, 0.55), vec2(2.16, 2.45)); vec3 inside = mix(vec3(0.20, 0.17, 0.14), vec3(0.50, 0.42, 0.32), (0.25 + 0.5 * noise(q * vec2(5.0, 2.0) + bx * 7.0)) * smoothstep(2.3, 0.7, q.y));
                    c = mix(c, mix(inside, sky, refl * 0.45), w); c = mix(c, trim * 1.3, max(gridLine(q.x - 1.2, 9.0, 0.05), gridLine(q.y - 2.0, 9.0, 0.045)) * w); glow = w * (1.0 - max(gridLine(q.x - 1.2, 9.0, 0.05), gridLine(q.y - 2.0, 9.0, 0.045))) * (0.50 + 0.30 * smoothstep(0.6, 2.4, q.y) + 0.35 * noise(vec2(q.x * 7.0 + bx * 3.0, floor(q.y * 3.2))));
                }
                c = mix(c, c * 0.65, box(p, vec2(-1.0, 0.0), vec2(999.0, 0.18)));
            } else {
                float fl = 3.1, by = floor((p.y - 3.3) / fl), bay = 1.95, bx = floor(p.x / bay); vec2 q = vec2(p.x - bx * bay, p.y - 3.3 - by * fl); cell = hash(vec2(bx * 3.0 + by, uSeed + by));
                vec3 tr = mix(uColor * 1.18, vec3(0.93, 0.91, 0.86), 0.55);
                c = mix(c, c * 0.72, box(q, vec2(0.36, 0.52), vec2(1.62, 2.62)));                               // Schatten der Laibung
                c = mix(c, tr, box(q, vec2(0.38, 0.62), vec2(1.57, 2.60)));
                float w = box(q, vec2(0.48, 0.72), vec2(1.47, 2.48)); vec3 cur = mix(vec3(0.13, 0.15, 0.18), vec3(0.78, 0.74, 0.66), step(0.45, cell) * (1.0 - box(q, vec2(0.68 + 0.1 * cell, 0.0), vec2(1.28 - 0.1 * cell, 3.0))));
                c = mix(c, mix(cur, sky, refl * (0.35 + 0.3 * smoothstep(0.7, 2.5, q.y))), w); c = mix(c, tr, max(gridLine(q.x - 0.975, 9.0, 0.055), gridLine(q.y - 1.86, 9.0, 0.05)) * w);
                c = mix(c, tr * 0.95, box(q, vec2(0.28, 0.50), vec2(1.67, 0.62))); c = mix(c, c * 0.7, box(q, vec2(0.30, 0.40), vec2(1.70, 0.50)));
                c = mix(c, tr * 0.85, box(vec2(p.x, q.y), vec2(-1.0, 0.0), vec2(999.0, 0.10)) * step(fract(uSeed * 0.21), 0.6));
                glow = w * (1.0 - max(gridLine(q.x - 0.975, 9.0, 0.055), gridLine(q.y - 1.86, 9.0, 0.05))) * (0.65 + 0.35 * cell);
            }
            lit = smoothstep(0.0, 0.08, cell - mix(mix(1.01, 0.72, uLamps), 0.30, uNight)); glow *= lit;
            return c;
        }

        void main() {
            vec3 v = vWorld - uCamPos; float dist = length(v); v /= max(dist, 1e-4);
            if (uProp > 0.5 && dot(vWorld - uCamPos, uLook) < uFigDist - 0.9) discard;   // steht vor der Figur
            if (dot(uWall.xyz, uWall.xyz) > 0.5 && dot(uCamPos, uWall.xyz) < uWall.w) discard;            // Kamera hinter der Wand
            vec3 n = normalize(vNrm); if (dot(n, v) > 0.0 && (uKind == 11 || uKind == 19 || uKind == 21 || uKind == 22 || uKind == 0)) n = -n;
            vec2 p = vWorld.xz; vec3 base = uColor; vec3 add = vec3(0.0); float recv = 1.0, near = clamp(1.6 - dist / 16.0, 0.0, 1.0);
            if (uKind == 1) {            // Gras
                float a = fbm(p * 0.22), b = fbm(p * 1.6), s = noise(vec2(p.x * 38.0 + 5.0 * noise(p * 3.0), p.y * 9.0)) * 0.6 + noise(p * 24.0) * 0.4;
                base = mix(uColor, uColor2, smoothstep(0.25, 0.8, a * 0.65 + b * 0.35)); base *= 0.86 + 0.16 * b + (s - 0.5) * 0.42 * near;
                base = mix(base, vec3(0.50, 0.42, 0.28), smoothstep(0.70, 0.82, fbm(p * 0.55 + 40.0)) * 0.35);
            } else if (uKind == 2) {     // Sand mit Windrippeln
                float w = p.x * 0.35 + p.y + 0.8 * fbm(p * 0.7), r = sin(w * 42.0 + 5.0 * noise(p * 1.3)); float k = near * (0.5 + 0.5 * noise(p * 0.5));
                n = normalize(n + vec3(0.10, 0.0, 0.26) * r * k); base = mix(uColor, uColor2, clamp(fbm(p * 0.35) * 0.8 - 0.12 + (1.0 - n.y) * 0.8, 0.0, 1.0)); base *= 0.93 + 0.14 * noise(p * 60.0) * near + 0.05 * r * k;
            } else if (uKind == 3) {     // Strand, Ufer, Meer
                float shore = -7.0 + 0.9 * (noise(vec2(p.x * 0.16, 1.0)) - 0.5) + 0.35 * (noise(vec2(p.x * 0.7, 3.0)) - 0.5), d = shore - p.y;
                float foot = noise(p * 3.1) * 0.6 + noise(p * 7.0) * 0.4; vec3 sand = uColor * (0.90 + 0.10 * fbm(p * 1.2) + 0.10 * noise(p * 70.0) * near);
                n = normalize(n + vec3(slope(p * 2.6).x, 0.0, slope(p * 2.6).y) * 0.10 * near * smoothstep(-1.0, -2.5, d)); sand *= 0.95 + 0.08 * foot;
                float wet = smoothstep(-2.2 + foot * 0.6, -0.3, d); sand = mix(sand, uColor * vec3(0.62, 0.58, 0.54), wet); vec3 sky = mix(uFogCol, uSkyTop, 0.35);
                float fr = pow(1.0 - clamp(-v.y, 0.0, 1.0), 4.0); base = mix(sand, sky, wet * fr * 0.55);
                if (d > -0.05) {
                    float calm = clamp(14.0 / dist, 0.05, 1.0); vec2 sl = slope(p * vec2(0.55, 1.3)) * 0.42 * calm + slope(p * vec2(2.2, 4.5) + 7.0) * 0.28 * near; vec3 wn = normalize(vec3(-sl.x * 0.35, 1.0, -sl.y * 0.6)); n = wn;
                    float f = 0.04 + 0.96 * pow(1.0 - clamp(dot(-v, wn), 0.0, 1.0), 5.0); vec3 deep = mix(vec3(0.42, 0.74, 0.72), uColor2, smoothstep(0.0, 9.0, d)); deep = mix(uColor * 0.72, deep, smoothstep(0.0, 1.6, d)); deep = mix(deep, uColor2 * 0.72, smoothstep(12.0, 70.0, d));
                    vec3 rf = mix(uFogCol, uSkyTop, clamp(reflect(v, wn).y * 1.6, 0.0, 1.0)); vec3 wcol = mix(deep, rf, clamp(f, 0.0, 0.75)); wcol *= 0.92 + mix(0.10, 0.20 * fbm(p * vec2(0.5, 1.6)), calm);
                    vec3 h = normalize(uKeyDir - v); add = uKeyCol * pow(max(dot(wn, h), 0.0), 140.0) * 0.6; base = mix(base, wcol, smoothstep(-0.05, 0.12, d));
                }
                float lace = fbm(p * vec2(2.4, 3.6)), fo = smoothstep(0.55, 0.0, abs(d - 0.18)) * smoothstep(0.30, 0.62, lace + 0.18); float w2 = 2.7 + 0.8 * noise(vec2(p.x * 0.35, 8.0)), w3 = 6.2 + 1.4 * noise(vec2(p.x * 0.22, 15.0));
                fo = max(fo, smoothstep(0.34, 0.0, abs(d - w2)) * smoothstep(0.42, 0.68, lace + 0.10)); fo = max(fo, smoothstep(0.30, 0.0, abs(d - w3)) * smoothstep(0.50, 0.72, lace) * 0.8); base = mix(base, vec3(0.97), clamp(fo, 0.0, 1.0));
            } else if (uKind == 4) {     // Schnee
                vec2 sl = slope(p * 0.9) * 0.22 + slope(p * 4.0) * 0.05 * near; n = normalize(n - vec3(sl.x, 0.0, sl.y)); base = mix(uColor2, uColor, clamp(0.45 + 0.75 * fbm(p * 0.45) + (n.y - 0.96) * 3.0, 0.0, 1.0)) * 1.22;
                add = vec3(step(0.9965, hash(p * 160.0))) * near * 0.35;
            } else if (uKind == 5) {     // Dielen
                float row = floor(p.y / 0.16), h = hash(vec2(row, 3.0)), len = 1.9, seg = floor((p.x + h * len) / len); vec2 q = vec2(p.x + hash(vec2(row, seg)) * 9.0, p.y + row * 3.7);
                base = wood(q, uColor * 1.05, uColor2, clamp(1.5 - dist / 6.0, 0.0, 1.0)) * (0.84 + 0.28 * hash(vec2(seg, row + 11.0))); float j = max(gridLine(p.y, 0.16, 0.005), gridLine(p.x + h * len, len, 0.005)); base *= 1.0 - 0.6 * j;
                float f = pow(1.0 - clamp(-v.y, 0.0, 1.0), 4.0); add = vec3(0.92, 0.95, 1.0) * f * 0.14;
            } else if (uKind == 6) {     // Fliesen
                vec2 id = floor(p / 0.6 + 0.5); base = uColor * (0.93 + 0.10 * hash(id)) * (0.96 + 0.08 * fbm(p * 3.0 + id * 5.0)); base = mix(base, uColor2, max(gridLine(p.x + 0.3, 0.6, 0.010), gridLine(p.y + 0.3, 0.6, 0.010)));
                add = vec3(pow(1.0 - clamp(-v.y, 0.0, 1.0), 4.0) * 0.16);
            } else if (uKind == 7) {     // Beton
                vec2 q = abs(n.y) > 0.5 ? p : vec2(vWorld.x + vWorld.z, vWorld.y); base = mix(uColor2, uColor, 0.25 + 0.75 * fbm(q * 1.4)) * (0.95 + 0.08 * noise(q * 45.0) * near);
            } else if (uKind == 8) {     // Teppich
                float t = noise(p * 170.0) * 0.5 + noise(p * 60.0) * 0.5; base = mix(uColor2, uColor, uSeed > 0.5 ? 1.0 : 0.3 + 0.7 * fbm(p * 2.0));
                if (uSeed > 0.5) { vec2 q = abs(vUv - 0.5) * 2.0; float e = max(q.x, q.y); vec2 g = abs(fract(p * 2.4) - 0.5); float orn = smoothstep(0.02, 0.0, abs(g.x + g.y - 0.28) - 0.035); base = mix(base, uColor2, max(orn * 0.65 * step(e, 0.80), box(vec2(e, 0.5), vec2(0.84, 0.0), vec2(0.90, 1.0)))); }
                base *= mix(0.96, 0.80 + 0.32 * t, near);
            } else if (uKind == 9) {     // Putz
                vec2 q = abs(n.y) > 0.5 ? p : vec2(vWorld.x + vWorld.z, vWorld.y); base *= 0.97 + 0.045 * fbm(q * 2.2) + 0.02 * noise(q * 60.0) * near;
                float y = vWorld.y; if (abs(n.y) < 0.5) base *= 0.90 + 0.10 * smoothstep(0.0, 0.5, y) * smoothstep(2.85, 2.35, y);
            } else if (uKind == 10) {    // Studio: Lichtkegel um die Figur
                float r = length(vec2(vWorld.x, vWorld.z + 0.4)), y = vWorld.y; float pool = exp(-r * r * 0.020) * 0.16 + 0.90; base *= pool * (1.0 - 0.14 * smoothstep(1.5, 6.5, y));
            } else if (uKind == 11 || uKind == 21) { // Laub, Nadeln, verschneit
                vec2 q = vec2(vWorld.x + vWorld.z * 0.6, vWorld.y * 1.1 + vWorld.z * 0.35); float l = noise(q * 9.0) * 0.55 + noise(q * 21.0) * 0.45, rim = abs(dot(n, v));
                if (uKind == 11 && l > 0.38 + rim * 2.2) discard; // ausgefranster Rand
                base = mix(uColor, uColor2, clamp(vUv.y * 0.45 + (l - 0.35) * 0.8, 0.0, 1.0)) * vUv.x * (0.60 + 0.75 * l); n = normalize(n + (vec3(noise(q * 8.0), noise(q * 8.0 + 31.0), noise(q * 8.0 + 57.0)) - 0.5) * 0.9);
                if (uKind == 21) base = mix(base, vec3(0.95, 0.97, 1.0), smoothstep(0.42, 0.62, vNrm.y * 0.75 + (l - 0.5) * 0.9 + (vUv.x - 0.8) * 0.5));
            } else if (uKind == 12) {    // Rinde; Seed 1: Möbelholz
                if (uSeed > 0.5) { vec2 q = abs(n.x) > 0.6 ? vec2(vWorld.y, vWorld.z) : vec2(vWorld.x, vWorld.y + vWorld.z); base = wood(q, uColor * 1.06, uColor * 0.80, 0.7); }
                else { float a = atan(vNrm.x, vNrm.z); float f = fbm(vec2(a * 5.0, vUv.y * 2.4)); base *= 0.62 + 0.75 * f; }
            } else if (uKind == 13) { float f = fbm(vWorld.xy * 2.6 + vWorld.z * 1.7), g = noise((vWorld.xz + vWorld.y) * 9.0); base *= 0.66 + 0.5 * f + 0.16 * g; base = mix(base, base * vec3(0.85, 1.0, 0.72), smoothstep(0.6, 0.95, vNrm.y) * vUv.y * 0.5);
            } else if (uKind == 14) { float gl; base = facade(vUv, dist, gl); add = vec3(1.0, 0.80, 0.48) * gl * mix(0.5, 0.85, uNight);
            } else if (uKind == 15) {    // Asphalt
                float f = fbm(p * 0.8), g = noise(p * 55.0); base = mix(uColor, uColor2, f * 0.7) * (0.90 + 0.22 * g * near); float cr = abs(fbm(p * 0.9 + 20.0) - 0.5); base *= 1.0 - 0.28 * smoothstep(0.004, 0.0, cr) * near * smoothstep(0.55, 0.7, noise(p * 0.25 + 3.0));
            } else if (uKind == 16) {    // Gehwegplatten im Versatz
                float row = floor(p.y / 0.4), x = p.x + mod(row, 2.0) * 0.3; vec2 id = vec2(floor(x / 0.6), row); base = uColor * (0.88 + 0.16 * hash(id)) * (0.93 + 0.12 * fbm(p * 4.0)); base = mix(base, uColor2 * 0.85, max(gridLine(x, 0.6, 0.012), gridLine(p.y, 0.4, 0.012)) * clamp(1.6 - dist / 30.0, 0.15, 1.0));
            } else if (uKind == 17) {    // Blick aus dem Fenster; Seed 1: Landschaftsbild
                vec2 q = vUv; float hz = uSeed > 0.5 ? 0.42 : 0.40; vec3 st = tm(vec3(0.42, 0.66, 0.90), vec3(0.42, 0.40, 0.62), vec3(0.03, 0.05, 0.13)), sh = tm(vec3(0.90, 0.95, 0.98), vec3(0.98, 0.70, 0.45), vec3(0.13, 0.18, 0.33));
                if (uSeed > 0.5) { st = vec3(0.93, 0.72, 0.50); sh = vec3(0.99, 0.90, 0.72); }
                vec3 c = mix(sh, st, smoothstep(hz, 1.0, q.y)); c = mix(c, vec3(1.0), smoothstep(0.52, 0.75, fbm(q * vec2(5.0, 9.0) + 2.0)) * 0.55 * step(uSeed, 0.5) * mix(1.0, 0.05, uNight));
                float t1 = hz + 0.07 * fbm(vec2(q.x * 9.0, 1.0)), t2 = hz - 0.10 + 0.16 * fbm(vec2(q.x * 5.0, 7.0)); vec3 gr = mix(vec3(0.33, 0.50, 0.27), vec3(0.03, 0.06, 0.07), uNight);
                if (uSeed > 0.5) { c = mix(c, vec3(0.55, 0.52, 0.62), step(q.y, t1 + 0.12 * fbm(vec2(q.x * 4.0, 3.0)))); gr = vec3(0.42, 0.45, 0.33); }
                c = mix(c, mix(gr, sh, 0.45), step(q.y, t1)); c = mix(c, gr * (0.7 + 0.6 * fbm(q * 40.0)), step(q.y, t2)); if (uSeed < 0.5) { fragColor = vec4(c, 1.0); return; } base = c;
            } else if (uKind == 18) {   // Lampen: leuchten ab der Dämmerung
            } else if (uKind == 19) { if (uSeed > 0.5) base = mix(uColor, uColor2, step(0.5, fract(vUv.x * 0.5))); base *= 0.93 + 0.10 * noise(vec2(vWorld.x * 90.0, vWorld.y * 90.0)) * near; if (uSeed < 0.5) base *= 0.88 + 0.12 * abs(sin(atan(vNrm.x, vNrm.z) * 7.0));
            } else if (uKind == 20) {    // Waldboden mit Laub
                float a = fbm(p * 0.5), l = noise(p * 19.0 + 4.0 * noise(p * 5.0)), m = noise(p * 33.0); base = mix(uColor, uColor2, smoothstep(0.35, 0.65, a)); base = mix(base, vec3(0.62, 0.42, 0.20), step(0.70, l) * near * 0.65); base = mix(base, vec3(0.45, 0.24, 0.14), step(0.80, m) * near * 0.5); base *= 0.72 + 0.45 * fbm(p * 6.0);
                float sun = smoothstep(0.55, 0.72, fbm(p * 0.42 + 9.0)); base *= 0.86 + 0.42 * sun;
            } else if (uKind == 22) base = mix(uColor * 0.80, mix(uColor, uColor2, vUv.y), smoothstep(0.0, 0.8, vUv.x));

            if (uNight > 0.0 && (uKind == 15 || uKind == 16)) { // Lichtkegel der Laternen
                vec2 a = vec2(mod(p.x + 43.0 + 8.0, 16.0) - 8.0, p.y + 8.15), b = vec2(mod(p.x + 35.5 + 8.0, 16.0) - 8.0, p.y + 2.05);
                add = base * vec3(1.0, 0.78, 0.46) * (exp(-dot(a, a) * 0.11) + exp(-dot(b, b) * 0.11)) * 1.9 * uNight;
            }
            if (uSpot > 0.5) base *= mix(0.50, 1.0, smoothstep(0.0, 1.0, vUv.x));
            float shade = 0.0;
            if (uShadowOn > 0.5 && dist < 60.0) {
                vec4 lp = uLightVP * vec4(vWorld + vNrm * 0.01, 1.0);
                vec3 c = lp.xyz / lp.w * 0.5 + 0.5;
                if (c.x > 0.0 && c.x < 1.0 && c.y > 0.0 && c.y < 1.0 && c.z <= 1.0) {
                    vec2 ts = vec2(1.0) / vec2(textureSize(uShadowMap, 0));
                    float sum = 0.0;
                    for (int y = -2; y <= 2; y++)
                        for (int x = -2; x <= 2; x++)
                            sum += texture(uShadowMap, vec3(c.xy + vec2(x, y) * ts * uShadowSpread, c.z - 0.002));
                    shade = (1.0 - sum / 25.0) * uShadowStrength * clamp(dot(vNrm, uKeyDir) * 4.0, 0.0, 1.0);
                }
            }
            vec3 light = uAmb + uKeyCol * max(dot(n, uKeyDir), 0.0)
                + uFillCol * max(dot(n, uFillDir), 0.0) + uRimCol * max(dot(n, uRimDir), 0.0);
            // Schatten als dunkle Schicht über der ganzen Fläche; Kulissen etwas zurückgenommen, damit die Figur im Vordergrund bleibt
            vec3 lit = base * (light * 0.76 + 0.19);
            if (uWinOn > 0.5 && vNrm.y > 0.9) { // Sonnenfleck durch das Fenster
                float t = (vWorld.z - uWinZ) / 0.95; vec2 w = vec2(vWorld.x + 0.42 * t, vWorld.y + t * 0.95); vec2 a = smoothstep(uWin.xz - 0.03, uWin.xz + 0.05, w) * (1.0 - smoothstep(uWin.yw - 0.05, uWin.yw + 0.03, w));
                float mid = smoothstep(0.02, 0.05, abs(w.x - (uWin.x + uWin.y) * 0.5)) * smoothstep(0.015, 0.045, abs(w.y - mix(uWin.z, uWin.w, 0.68))); lit += base * vec3(1.0, 0.93, 0.78) * a.x * a.y * mid * 0.50;
            }
            vec3 col = lit * uTint * (1.0 - shade) + add * (uKind == 14 ? 1.0 : 1.0 - shade * 0.7) * (uKind == 14 ? 1.0 : mix(1.0, 0.35, uNight));
            if (uKind == 18) col = mix(col, uColor * 1.04, uLamps);
            if (vNrm.y > 0.9) {
                float blob = 0.0;
                for (int i = 0; i < uBlobCount; i++) {
                    float r = length(vWorld.xz - uBlobs[i]) / 0.45;
                    float a = r < 0.55 ? mix(0.4392, 0.1882, r / 0.55) : r < 1.0 ? mix(0.1882, 0.0, (r - 0.55) / 0.45) : 0.0;
                    blob = max(blob, a * uBlobOpacity);
                }
                col *= 1.0 - blob;
            }
            // helle Flächen weich begrenzen statt zu Weiß abzuschneiden
            vec3 hi = max(col - 0.72, vec3(0.0)); col = min(col, vec3(0.72)) + 0.28 * (1.0 - exp(-hi / 0.28));
            if (uFogDist > 0.0) col = mix(col, uFogCol, 1.0 - exp(-pow(dist / uFogDist, 1.6)));
            col += (hash(gl_FragCoord.xy) - 0.5) / 200.0; // gegen Farbstufen in Verläufen
            fragColor = vec4(col, 1.0);
        }
        """;

    /// <summary>Hintergrund: Himmel mit Wolken und fernen Silhouetten je Blickrichtung, oder ein Bild in einem Rechteck (NDC).</summary>
    public const string BackVs = """
        #version 300 es
        uniform vec4 uRect;   // x0, y0, x1, y1 in NDC
        out vec2 vUv;
        void main() {
            vec2 c = vec2(float(gl_VertexID & 1), float((gl_VertexID >> 1) & 1));
            vUv = vec2(c.x, 1.0 - c.y);
            gl_Position = vec4(mix(uRect.xy, uRect.zw, c), 0.0, 1.0);
        }
        """;

    public const string BackFs = """
        #version 300 es
        precision highp float;
        precision highp int;
        in vec2 vUv;               // v = 0 oben
        uniform int uMode;         // 0 Himmel, 1 Bild
        uniform vec3 uTop;
        uniform vec3 uHorizon;
        uniform vec3 uLook; uniform vec3 uRight; uniform vec3 uUp;
        uniform vec2 uTan;         // halbes Sichtfeld (x, y)
        uniform float uClouds;
        uniform int uRidge;        // 0 keine, 1 Hügel, 2 Berge, 3 Tafelberge, 4 Bäume, 5 Inseln
        uniform vec3 uRidgeCol;
        uniform float uEve; uniform float uNight;   // Anteil Abend, Nacht
        uniform vec3 uSun; uniform vec3 uMoon;
        vec3 tm(vec3 d, vec3 e, vec3 n) { return mix(mix(d, e, uEve), n, uNight); }
        uniform sampler2D uTex;
        out vec4 fragColor;
        float hash(vec2 p) {
            uvec2 q = uvec2(ivec2(floor(p)) + ivec2(32768));
            uint h = q.x * 374761393u + q.y * 668265263u; h = (h ^ (h >> 13)) * 1274126177u;
            return float((h ^ (h >> 16)) & 0xffffffu) / 16777215.0;
        }
        float noise(vec2 p) {
            vec2 i = floor(p), f = fract(p); f = f * f * (3.0 - 2.0 * f);
            return mix(mix(hash(i), hash(i + vec2(1, 0)), f.x), mix(hash(i + vec2(0, 1)), hash(i + vec2(1, 1)), f.x), f.y);
        }
        float fbm(vec2 p) { float s = 0.0, a = 0.5; for (int i = 0; i < 5; i++) { s += a * noise(p); p = p * 2.03 + vec2(17.3, 9.1); a *= 0.5; } return s / 0.96875; }
        void main() {
            if (uMode == 1) { fragColor = texture(uTex, vUv); return; }
            vec3 d = normalize(uLook + uRight * (vUv.x * 2.0 - 1.0) * uTan.x + uUp * (1.0 - vUv.y * 2.0) * uTan.y);
            float e = max(d.y, 0.0); vec3 c = mix(uHorizon, uTop, 1.0 - exp(-e * 4.2));
            { // Sonne dort, wo das Hauptlicht herkommt
                float s = max(dot(d, uSun), 0.0), day = 1.0 - uNight; vec3 g = mix(vec3(1.0, 0.96, 0.86) * (pow(s, 90.0) * 0.45 + pow(s, 8.0) * 0.10), vec3(1.0, 0.55, 0.22) * (pow(s, 24.0) * 0.40 + pow(s, 4.0) * 0.12), uEve) * day; c = 1.0 - (1.0 - c) * (1.0 - min(g, vec3(1.0)));
                c = mix(c, mix(vec3(1.0, 1.0, 0.96), vec3(1.0, 0.95, 0.80), uEve), smoothstep(0.9988, 0.9993, s) * day);
            }
            if (uNight > 0.0) { // Sterne und Mond
                vec3 c0 = c;
                vec2 q = vec2(atan(d.x, d.z) * 90.0, asin(clamp(d.y, -1.0, 1.0)) * 110.0); float h = hash(q); vec2 f = fract(q) - 0.5; c += vec3(0.9, 0.95, 1.0) * step(0.975, h) * smoothstep(0.32, 0.05, length(f)) * smoothstep(0.03, 0.25, d.y) * (0.35 + 0.65 * hash(q + 91.0));
                float s = dot(d, uMoon); c += vec3(0.30, 0.36, 0.52) * pow(max(s, 0.0), 60.0); c = mix(c, vec3(0.96, 0.95, 0.88) * (0.88 + 0.12 * noise(d.xy * 90.0)), smoothstep(0.99925, 0.9994, s)); c = mix(c0, c, uNight * uNight);
            }
            if (d.y > 0.0 && uClouds > 0.0) { // Wolkendecke in fester Höhe, zum Horizont hin dichter und blasser
                vec2 p = d.xz / (d.y + 0.10) * 0.85 + vec2(3.1, 1.7); float w = fbm(p + 0.35 * fbm(p * 2.1)), t = mix(0.72, 0.42, uClouds), m = smoothstep(t, t + 0.20, w), under = smoothstep(t + 0.05, t + 0.42, fbm(p + vec2(0.10, 0.16)));
                vec3 top = tm(vec3(1.0), vec3(1.0, 0.76, 0.60), vec3(0.16, 0.20, 0.32)), sh = tm(vec3(0.76, 0.82, 0.90), vec3(0.60, 0.44, 0.56), vec3(0.07, 0.09, 0.18));
                c = mix(c, mix(top, sh, under * 0.75), m * smoothstep(0.0, 0.10, d.y) * 0.92);
            }
            if (uRidge > 0) { // Silhouetten am Horizont, hinten blasser
                vec2 a = normalize(d.xz); float el = d.y / max(length(d.xz), 1e-4);
                for (int i = 0; i < 3; i++) {
                    float k = float(2 - i), h = 0.0, f = 1.0; vec2 q = a * (3.0 + k * 1.7) + vec2(k * 13.7 + 4.0, k * 5.1 + 9.0);
                    if (uRidge == 1) h = 0.010 + k * 0.020 + 0.055 * fbm(q);
                    else if (uRidge == 2) { float r = 1.0 - abs(noise(q * 2.1) * 2.0 - 1.0), r2 = 1.0 - abs(noise(q * 5.3 + 3.0) * 2.0 - 1.0), r3 = 1.0 - abs(noise(q * 12.0 + 8.0) * 2.0 - 1.0); h = 0.006 + k * 0.030 + 0.070 * r * (0.55 + 0.45 * r2) + 0.022 * r2 + 0.009 * r3; }
                    else if (uRidge == 3) h = i == 2 ? 0.006 + 0.012 * fbm(q * 2.0) : smoothstep(0.52, 0.60 + 0.05 * noise(q * 14.0), fbm(q * 2.6)) * (0.022 + 0.014 * k + 0.010 * noise(q * 3.0)) + 0.006 + 0.007 * fbm(q * 9.0);
                    else if (uRidge == 4) h = 0.10 + k * 0.05 + 0.07 * fbm(q * 5.0) + 0.05 * noise(a * (60.0 + k * 20.0) + 200.0);
                    else { if (i > 0) continue; h = max(0.0, fbm(q * 1.1) - 0.56) * 0.32; }
                    vec3 rc = mix(uRidgeCol, uHorizon, 0.25 + k * 0.24); float fw = 0.0012; 
                    if (uRidge == 2) { float az = atan(a.x, a.y), snow = smoothstep(0.42, 0.58, (el - k * 0.030) / 0.085 + 0.75 * (fbm(vec2(az * 45.0, el * 160.0)) - 0.5)); vec3 sn = tm(vec3(0.97), vec3(0.98, 0.80, 0.74), vec3(0.30, 0.36, 0.52)); rc = mix(rc, mix(sn, uHorizon, k * 0.22), snow * (0.72 + 0.28 * noise(vec2(atan(a.x, a.y) * 60.0, el * 40.0)))); }
                    else if (uRidge == 3) rc *= 0.90 + 0.10 * noise(vec2(3.0, el * 420.0)) + 0.10 * fbm(vec2(atan(a.x, a.y) * 60.0, el * 90.0));
                    else rc *= 0.94 + 0.12 * fbm(vec2(atan(a.x, a.y) * 40.0, el * 120.0));
                    c = mix(c, rc, (1.0 - smoothstep(h - fw, h + fw, el)) * step(0.0005, h)); c = mix(c, uHorizon, (1.0 - smoothstep(0.0, h + 0.004, el)) * (uRidge == 4 ? 0.97 : 0.45) * step(0.0005, h));
                }
            }
            if (d.y <= 0.0) c = uHorizon;
            fragColor = vec4(c, 1.0);
        }
        """;
}
