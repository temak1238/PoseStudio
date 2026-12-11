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
        uniform float uToonShadow;    // Helligkeit der Schattenstufe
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
            if (uMode == 2) { fragColor = vec4(uColor, 1.0); return; }
            if (uMode == 1) {
                // zwei Stufen: Schatten, wenn die Fläche vom Licht weg zeigt oder verdeckt ist
                bool dark = ndl < 0.08 || shadow * uShadowStrength > 0.5;
                vec3 sh = uColor * vec3(uToonShadow, uToonShadow * 0.9, uToonShadow * 0.97);
                fragColor = vec4(dark ? sh : uColor, 1.0);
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

    /// <summary>Kulissen: Farbe oder Bild, diffus beleuchtet + 22 % Eigenleuchten (wie im WPF-SetBuilder),
    /// Schatten der Figuren über die Schattenkarte, Kontaktschatten auf waagrechten Flächen.</summary>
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
        precision highp sampler2DShadow;
        in vec3 vWorld;
        in vec3 vNrm;
        in vec2 vUv;
        uniform vec3 uColor;
        uniform sampler2D uTex;
        uniform float uHasTex;
        uniform vec2 uRepeat;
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
        void main() {
            vec3 base = uColor;
            if (uHasTex > 0.5) base *= texture(uTex, vUv * uRepeat).rgb;
            vec3 n = normalize(vNrm);
            float shade = 0.0;
            if (uShadowOn > 0.5) {
                vec4 lp = uLightVP * vec4(vWorld + n * 0.01, 1.0);
                vec3 c = lp.xyz / lp.w * 0.5 + 0.5;
                if (c.x > 0.0 && c.x < 1.0 && c.y > 0.0 && c.y < 1.0 && c.z <= 1.0) {
                    vec2 ts = vec2(1.0) / vec2(textureSize(uShadowMap, 0));
                    float sum = 0.0;
                    for (int y = -2; y <= 2; y++)
                        for (int x = -2; x <= 2; x++)
                            sum += texture(uShadowMap, vec3(c.xy + vec2(x, y) * ts * uShadowSpread, c.z - 0.002));
                    shade = (1.0 - sum / 25.0) * uShadowStrength * clamp(dot(n, uKeyDir) * 4.0, 0.0, 1.0);
                }
            }
            vec3 light = uAmb + uKeyCol * max(dot(n, uKeyDir), 0.0)
                + uFillCol * max(dot(n, uFillDir), 0.0) + uRimCol * max(dot(n, uRimDir), 0.0);
            // Schatten wie im WPF-Export als dunkle Schicht über der ganzen Fläche
            vec3 col = (base * light + base * 0.22) * (1.0 - shade);
            if (n.y > 0.9) {
                float blob = 0.0;
                for (int i = 0; i < uBlobCount; i++) {
                    float r = length(vWorld.xz - uBlobs[i]) / 0.45;
                    float a = r < 0.55 ? mix(0.4392, 0.1882, r / 0.55) : r < 1.0 ? mix(0.1882, 0.0, (r - 0.55) / 0.45) : 0.0;
                    blob = max(blob, a * uBlobOpacity);
                }
                col *= 1.0 - blob;
            }
            fragColor = vec4(min(col, vec3(1.0)), 1.0);
        }
        """;

    /// <summary>Hintergrund: Himmelverlauf über das ganze Bild oder ein Bild in einem Rechteck (NDC).</summary>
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
        in vec2 vUv;               // v = 0 oben
        uniform int uMode;         // 0 Himmel, 1 Bild
        uniform vec3 uTop;
        uniform vec3 uHorizon;
        uniform float uH;          // Horizont als Anteil der Höhe von oben
        uniform sampler2D uTex;
        out vec4 fragColor;
        void main() {
            if (uMode == 1) { fragColor = texture(uTex, vUv); return; }
            float t = clamp(vUv.y / max(uH, 0.0001), 0.0, 1.0);
            fragColor = vec4(mix(uTop, uHorizon, t), 1.0);
        }
        """;
}
