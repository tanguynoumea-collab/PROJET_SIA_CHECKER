using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SiaCheck.Viewer.Services;

/// <summary>Contrôle de fiabilité d'un MDP (sia_check.benchmark._controles), dans l'ordre du moteur.</summary>
public sealed class BenchmarkCheck
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("detail")] public string Detail { get; set; } = "";
}

public sealed class BenchmarkProject
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("nom")] public string Name { get; set; } = "";
    [JsonPropertyName("fichier")] public string File { get; set; } = "";
    [JsonPropertyName("infos")] public Dictionary<string, JsonElement> Infos { get; set; } = [];
    [JsonPropertyName("score")] public double Score { get; set; }
    /// <summary>Admis dans les références (SP et SN cohérentes).</summary>
    [JsonPropertyName("fiable")] public bool Reliable { get; set; }
    [JsonPropertyName("controles")] public List<BenchmarkCheck> Checks { get; set; } = [];
    /// <summary>Carte d'identité (docs/CARTE_IDENTITE.md) ; null dans un benchmark.json d'avant la carte.</summary>
    [JsonPropertyName("carte")] public IdentityCard? Card { get; set; }

    public string? Info(string key) =>
        Infos.TryGetValue(key, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? v.ToString() : null;

    /// <summary>
    /// ID projet HRS, facultatif (décision V8 du 04.12.2026) : <see cref="Id"/> est la clé du moteur, l'ID HRS s'il existe,
    /// sinon tirée du nom du fichier. Un benchmark.json d'avant n'a pas <c>id_hrs</c> : sa clé numérique en tient lieu.
    /// </summary>
    public string IdHrs =>
        Infos.ContainsKey("id_hrs") ? Info("id_hrs") ?? "" : Id.Length > 0 && Id.All(char.IsAsciiDigit) ? Id : "";

    /// <summary>Bâtiments du MDP (feuille InfosBatiment), pour la forme par bâtiment.</summary>
    public IReadOnlyList<string> Buildings =>
        Infos.TryGetValue("batiments", out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList() : [];

    /// <summary>Forme des bâtiments, texte du MDP (BuildingShapes), d'après « formes » du moteur.</summary>
    public string Shapes =>
        Infos.TryGetValue("formes", out var v) && v.ValueKind == JsonValueKind.Object
            ? BuildingShapes.Encode(v.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String)
                                     .ToDictionary(p => p.Name, p => p.Value.GetString()!)) : "";
}

/// <summary>benchmark.json, écrit par <c>sia-check --benchmark</c> ; seuls les champs de l'accueil sont lus ici.</summary>
public sealed class BenchmarkData
{
    [JsonPropertyName("genere")] public DateTime Generated { get; set; }
    [JsonPropertyName("projets")] public List<BenchmarkProject> Projects { get; set; } = [];
    [JsonPropertyName("erreurs")] public List<string> Errors { get; set; } = [];
    /// <summary>Listes déroulantes de la fiche « Identité du projet », lues dans le gabarit MDP par le moteur.</summary>
    [JsonPropertyName("listes")] public Dictionary<string, List<string>>? Lists { get; set; }
}

public static class BenchmarkBase
{
    /// <summary>Le benchmark lu, null s'il n'existe pas ou est illisible (il sera régénéré).</summary>
    public static BenchmarkData? Load(string path)
    {
        try
        {
            if (!System.IO.File.Exists(path)) return null;
            using var s = System.IO.File.OpenRead(path);
            return JsonSerializer.Deserialize<BenchmarkData>(s);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    public static IEnumerable<string> MdpFiles(string folder) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "MDP*.xlsx").Where(f => !Path.GetFileName(f).StartsWith("~$"))
            : [];

    /// <summary>
    /// Le benchmark est à refaire si un MDP est plus récent que lui, ou si le dossier a changé depuis (fichier ajouté,
    /// retiré ou renommé : la date du dossier bouge).
    /// </summary>
    public static bool IsStale(string folder, string json)
    {
        if (!System.IO.File.Exists(json)) return true;
        var built = System.IO.File.GetLastWriteTime(json);
        return Directory.GetLastWriteTime(folder) > built || MdpFiles(folder).Any(f => System.IO.File.GetLastWriteTime(f) > built);
    }

    /// <summary>
    /// Forme comparable d'un nom (sia_check.benchmark.slug) : sans accents, en minuscules, tout le reste en tirets.
    /// Deux projets de même slug ont le même nom pour le moteur, qui les refuse.
    /// </summary>
    public static string Slug(string? text)
    {
        var d = (text ?? "").Normalize(System.Text.NormalizationForm.FormKD);
        var s = new string(d.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c)
                                        != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
        return System.Text.RegularExpressions.Regex.Replace(s, "[^a-z0-9]+", "-").Trim('-');
    }

    /// <summary>ID HRS tel que le moteur l'écrit (« 1778.0 » d'Excel → « 1778 »), vide s'il n'y en a pas.</summary>
    public static string NormalizeId(string? id)
    {
        var t = (id ?? "").Trim();
        return double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)
               && Math.Abs(v) < 1e15 ? ((long)Math.Truncate(v)).ToString(System.Globalization.CultureInfo.InvariantCulture) : t;
    }

    /// <summary>
    /// Clé d'un MDP dans la base (sia_check.benchmark._id) : l'ID HRS, sinon le numéro du fichier (« MDP-1778-… »),
    /// sinon le slug du nom du fichier. Elle nomme sa maquette (MAQ-&lt;clé&gt;) et ses données SIG (SIG-&lt;clé&gt;).
    /// </summary>
    public static string Key(string? idHrs, string fileName)
    {
        if (NormalizeId(idHrs) is { Length: > 0 } id) return id;
        if (System.Text.RegularExpressions.Regex.Match(fileName, @"^MDP-(\d+)") is { Success: true } m) return m.Groups[1].Value;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        return Slug(System.Text.RegularExpressions.Regex.Replace(stem, @"^MDP[-_ ]*", "")) is { Length: > 0 } k ? k : stem;
    }

    /// <summary>
    /// Nom du fichier d'un MDP : « MDP-1778-Nom.xlsx » avec un ID HRS, « MDP-Nom.xlsx » sans. Un nom qui commence par un
    /// chiffre est précédé d'un « _ », pour ne pas être lu comme un ID (« MDP-_2024_Résidence.xlsx »).
    /// </summary>
    public static string FileName(string? idHrs, string name)
    {
        var n = AiReviewFiles.Prefix(name);
        return NormalizeId(idHrs) is { Length: > 0 } id ? $"MDP-{id}-{n}.xlsx"
               : $"MDP-{(n.Length > 0 && char.IsDigit(n[0]) ? "_" : "")}{n}.xlsx";
    }

    /// <summary>
    /// Projet de la base qui correspond à une identité : même ID HRS s'il y en a un, sinon même nom (slug).
    /// null si aucun, ou si la base n'est pas lue.
    /// </summary>
    public static BenchmarkProject? Find(BenchmarkData? data, string? idHrs, string? name)
    {
        if (data is null) return null;
        var id = NormalizeId(idHrs);
        if (id.Length > 0 && data.Projects.FirstOrDefault(p => p.IdHrs == id) is { } byId) return byId;
        var slug = Slug(name);
        return slug.Length == 0 ? null : data.Projects.FirstOrDefault(p => Slug(p.Name) == slug && (id.Length == 0 || p.IdHrs.Length == 0));
    }

    /// <summary>
    /// Autre projet de la base qui porte déjà ce nom (le nom est la clé, sans doublon) ; <paramref name="self"/> est le
    /// MDP remplacé ou modifié, qui garde le droit à son nom.
    /// </summary>
    public static BenchmarkProject? NameTaken(BenchmarkData? data, string? name, BenchmarkProject? self)
    {
        var slug = Slug(name);
        return data is null || slug.Length == 0 ? null
            : data.Projects.FirstOrDefault(p => Slug(p.Name) == slug && !string.Equals(p.File, self?.File, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>MDP déjà dans la base pour cet ID projet (« MDP-1778-… », « MDP-1778.00_… »), à remplacer plutôt qu'à doubler.</summary>
    public static string? FindById(string folder, string id) =>
        MdpFiles(folder).FirstOrDefault(f =>
            System.Text.RegularExpressions.Regex.Match(Path.GetFileName(f), @"^MDP-(\d+)") is { Success: true } m &&
            m.Groups[1].Value == id.Trim());
}
