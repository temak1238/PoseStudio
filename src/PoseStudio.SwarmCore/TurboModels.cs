using System.Text.RegularExpressions;

namespace PoseStudio.Swarm;

/// <summary>
/// Erkennt Turbo-/Lightning-/LCM-Modelle (für wenige Schritte und kleine CFG trainiert), für die Option
/// „Turbo-Modelle mit wenigen Schritten nachbessern“ (<see cref="SwarmSettings.RefineTurboAuto"/>). Das feine Raster beim
/// Nachbessern auf doppelter Auflösung kommt nicht vom Turbo-Modell, sondern von der Auflösung – dagegen hilft
/// <see cref="SwarmSettings.RefinerTiling"/>. Erkannt wird:
/// <list type="bullet">
/// <item>am Dateinamen oder Titel: turbo, lightning, lcm, dmd, hyper-sd, schnell, flash – aber nicht „nonturbo“/„non-turbo“;</item>
/// <item>an der Modellbeschreibung aus SwarmUI (Civitai-Text): alle CFG-Empfehlungen höchstens 2 (z. B. „CFG 1“, „CFG 1,2-1,8“).</item>
/// </list>
/// </summary>
public static class TurboModels
{
    /// <summary>Schritte beim Nachbessern mit einem Turbo-Modell, wenn im Feld nichts (0) eingetragen ist.</summary>
    public const int RefineSteps = 8;
    /// <summary>Höchste CFG beim Nachbessern mit einem Turbo-Modell, wenn im Feld nichts (0) eingetragen ist.</summary>
    public const double RefineMaxCfg = 3;

    private static readonly Regex NameRx = new(@"(?<!non[-_ ]?)(turbo|trubo|lightning|lcm|dmd2?|hyper[-_ ]?sd|schnell|flash)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // CFG-Empfehlungen in der Beschreibung: „CFG 1“, „CFG: 1.0-2.0“, „CFG Scale: 1,2-1,8“, „cfg: 3-6“
    private static readonly Regex DescRx = new(@"\bcfg(\s*scale)?\s*[:=]?\s*(?<a>\d+([.,]\d+)?)(\s*[-–~]\s*(?<b>\d+([.,]\d+)?))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsTurbo(string? name, string? title = null, string? description = null)
        => NameRx.IsMatch(name ?? "") || NameRx.IsMatch(title ?? "") || DescribesTurbo(description);

    /// <summary>Beschreibung empfiehlt nur kleine CFG (alle Angaben ≤ 2). Nennt sie daneben auch normale Werte
    /// (z. B. „Turbo-Version: CFG 1, dieses Modell: CFG 4-6“), zählt sie nicht.</summary>
    public static bool DescribesTurbo(string? description)
    {
        double max = 0; int n = 0;
        foreach (Match m in DescRx.Matches(description ?? ""))
        {
            foreach (var g in new[] { m.Groups["a"], m.Groups["b"] })
                if (g.Success && double.TryParse(g.Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
                    max = Math.Max(max, v);
            n++;
        }
        return n > 0 && max <= 2;
    }

    public static bool IsTurbo(SwarmModel m) => IsTurbo(m.Name, m.Title, m.Description);

    /// <summary>Prüffunktion für <see cref="SwarmSettings.BuildRefine"/> aus der Modellliste des Servers;
    /// unbekannte Modelle werden nur am Namen geprüft.</summary>
    public static Func<string, bool> Lookup(IEnumerable<SwarmModel> models) => id =>
    {
        var m = models.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase) || x.Name.Equals(id, StringComparison.OrdinalIgnoreCase));
        return m != null ? IsTurbo(m) : IsTurbo(id);
    };
}
