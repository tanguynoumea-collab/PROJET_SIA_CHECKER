using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SiaCheck.Viewer.Services;

// Roadmap d'intégration (docs/V8_PLAN.md, parties 2 et 3) : l'inventaire écrit par le moteur (sia-check --roadmap), le
// suivi partagé de chaque projet et l'équipe. Tout est rangé dans SIA CHECKER\Roadmap, synchronisé par OneDrive :
//   inventaire.json      projets repérés (moteur, recalculé à chaque mise à jour ; l'app ne l'écrit jamais)
//   Suivi\<clé>.json     état partagé d'un projet : un fichier par projet, chacun n'écrit que celui qu'il touche
//   Equipe\<login>.json  une personne qui a ouvert la roadmap : un fichier par personne, jamais de conflit d'écriture

/// <summary>IFC retenu par le scan pour un projet (chemin sur le serveur, lu en lecture seule).</summary>
public sealed class RoadmapIfc
{
    public string Fichier { get; set; } = "";
    public string Chemin { get; set; } = "";
    public string Logiciel { get; set; } = "";
    public string Detail { get; set; } = "";
    /// <summary>Pièces et niveaux présents : la génération (V4) peut en tirer les surfaces.</summary>
    public bool Exploitable { get; set; }
}

/// <summary>Affaire Easy-KUTCH native (.wdz) dont l'IFC ATTIC est à exporter.</summary>
public sealed class RoadmapEasyKutch
{
    public string Chemin { get; set; } = "";
    public double Mo { get; set; }
    public string Date { get; set; } = "";
}

public sealed class RoadmapNative
{
    public string Chemin { get; set; } = "";
    public string Logiciel { get; set; } = "";
}

/// <summary>
/// Carte d'identité repérée au scan (fiche d'ouverture, ligne de la liste HRS si le rapprochement est sûr) : préremplit
/// la fiche du projet créé depuis la roadmap. Une valeur absente est vide.
/// </summary>
public sealed class RoadmapIdentity
{
    public string Nom { get; set; } = "";
    public string Commune { get; set; } = "";
    public string Canton { get; set; } = "";
    /// <summary>Rue et localité tirées de la « Situation du bâtiment » de la fiche d'ouverture.</summary>
    public string Adresse { get; set; } = "";
    /// <summary>Surface du terrain en m², sans séparateur (« 4250 »).</summary>
    public string Terrain { get; set; } = "";
    /// <summary>« Type de bâtiment » de la fiche d'ouverture (« Mixte », « Logements »…).</summary>
    public string TypeBatiment { get; set; } = "";
    /// <summary>« Type de projet » de la fiche d'ouverture (« Construction », « Rénovation »…).</summary>
    public string TypeProjet { get; set; } = "";
    /// <summary>« Unité de référence » de la fiche d'ouverture (« Logements (221), Chambres hôtel (160) »).</summary>
    public string UniteRef { get; set; } = "";
    /// <summary>Affectations cochées dans la liste HRS (« Logement, Commerce »).</summary>
    public string Affectation { get; set; } = "";
    public string Logements { get; set; } = "";
    public string MaitreOuvrage { get; set; } = "";
    /// <summary>D'où viennent ces valeurs : « fiche d'ouverture, liste HRS ».</summary>
    public string Sources { get; set; } = "";
}

/// <summary>Un projet de l'inventaire : les colonnes du tableau roadmap, plus de quoi le démarrer.</summary>
public sealed class RoadmapProject
{
    /// <summary>Clé stable (nom du dossier) : nomme le fichier de suivi, ne change pas d'une mise à jour à l'autre.</summary>
    public string Cle { get; set; } = "";
    public string Nom { get; set; } = "";
    public string Origine { get; set; } = "";
    /// <summary>Dossier du projet sur le serveur (lecteur, « I:\… ») ; vide pour un projet Treegram sans dossier.</summary>
    public string Chemin { get; set; } = "";
    /// <summary>Même dossier, en chemin réseau (\\serveur\partage\…) : pour un poste où le lecteur n'est pas monté.</summary>
    public string Lien { get; set; } = "";
    /// <summary>État roadmap complet : « Projet BIM OK (IFC ATTIC à exporter) ».</summary>
    public string Etat { get; set; } = "";
    /// <summary>État roadmap sans précision : Projet Treegram, Projet BIM OK, Projet Plan, Minimum non atteint.</summary>
    public string Categorie { get; set; } = "";
    public string Ifc { get; set; } = "";
    public string Plans { get; set; } = "";
    public string Infos { get; set; } = "";
    public string Remarques { get; set; } = "";
    public string Notes { get; set; } = "";
    public string Dossier { get; set; } = "";
    public string Canton { get; set; } = "";
    public string Annee { get; set; } = "";
    /// <summary>Code affaire HRS sûr ou vérifié (« 1746.00 ») ; vide sinon.</summary>
    public string Code { get; set; } = "";
    public string Treegram { get; set; } = "";
    public RoadmapIfc? IfcRetenu { get; set; }
    public RoadmapEasyKutch? Easykutch { get; set; }
    public RoadmapNative? MaquetteNative { get; set; }
    /// <summary>Absente d'un inventaire écrit avant le 07.12.2026 : la fiche est alors tirée du nom du dossier.</summary>
    public RoadmapIdentity Identite { get; set; } = new();
}

public sealed class RoadmapInventory
{
    public int Version { get; set; }
    public string Titre { get; set; } = "";
    /// <summary>Date du calcul, au format suisse (« 07.12.2026 09:33 »).</summary>
    public string Etabli { get; set; } = "";
    public string Tableau { get; set; } = "";
    public Dictionary<string, int> Compteurs { get; set; } = [];
    public List<RoadmapProject> Projets { get; set; } = [];
}

/// <summary>Suivi du traitement d'un projet, partagé par l'équipe.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoadmapStatus>))]
public enum RoadmapStatus
{
    [JsonStringEnumMemberName("a_traiter")] ToDo,
    [JsonStringEnumMemberName("en_cours")] InProgress,
    [JsonStringEnumMemberName("traite")] Done,
    /// <summary>Inexploitable ou hors périmètre (décision du 07.12.2026), avec sa raison.</summary>
    [JsonStringEnumMemberName("ecarte")] Discarded,
}

public sealed class RoadmapEvent
{
    public RoadmapStatus Etat { get; set; }
    public string Par { get; set; } = "";
    public DateTime Date { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>Fichier Suivi\&lt;clé&gt;.json : l'app le relit juste avant d'écrire (<see cref="Revision"/>).</summary>
public sealed class RoadmapTrack
{
    public RoadmapStatus Etat { get; set; } = RoadmapStatus.ToDo;
    /// <summary>Login de la personne à qui le projet est confié (facultatif).</summary>
    public string? AssigneA { get; set; }
    /// <summary>Login de la personne qui le traite en ce moment (« En traitement par XX »).</summary>
    public string? PrisPar { get; set; }
    public DateTime? Depuis { get; set; }
    /// <summary>Augmente à chaque écriture : un changement entre la lecture et l'écriture est refusé.</summary>
    public int Revision { get; set; }
    /// <summary>Raison d'un projet écarté.</summary>
    public string? Raison { get; set; }
    /// <summary>Projet SIA Check créé au démarrage (dossier du projet généré depuis l'IFC).</summary>
    public string? Projet { get; set; }
    public List<RoadmapEvent> Historique { get; set; } = [];
}

/// <summary>Une personne de l'équipe : son login Windows et le nom affiché.</summary>
public sealed class RoadmapMember
{
    public string Id { get; set; } = "";
    public string Nom { get; set; } = "";
    public DateTime Vu { get; set; }
}

/// <summary>Suivi lu sur le disque : le fichier, et une copie de conflit OneDrive s'il y en a une.</summary>
public sealed record RoadmapTrackState(RoadmapTrack Track, bool Conflict);

/// <summary>Résultat d'une écriture du suivi : refusée (quelqu'un d'autre l'a changé, fichier inaccessible) ou faite.</summary>
public sealed record RoadmapWrite(RoadmapTrack Track, string? Refused)
{
    public bool Ok => Refused is null;
}

/// <summary>Dossier de la roadmap et ses fichiers partagés.</summary>
public sealed class RoadmapStore(string folder)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Folder { get; } = folder;
    public string InventoryFile => Path.Combine(Folder, "inventaire.json");
    /// <summary>Réglages et décisions de la commande du moteur (sia-check --roadmap --reglages).</summary>
    public string SettingsFile => Path.Combine(Folder, "roadmap.json");
    public string TrackDir => Path.Combine(Folder, "Suivi");
    public string TeamDir => Path.Combine(Folder, "Equipe");
    /// <summary>Projets SIA Check créés depuis la roadmap (un dossier par projet, nom unique).</summary>
    public string ProjectsDir => Path.Combine(Folder, "Projets");

    public string TrackFile(string key) => Path.Combine(TrackDir, key + ".json");

    /// <summary>
    /// Chemin du projet créé, tel qu'écrit dans le suivi : relatif au dossier de la roadmap (« Projets\Tour-Alpha »)
    /// quand il y est rangé, pour qu'un collègue — dont le dossier synchronisé a un autre chemin — le retrouve.
    /// </summary>
    public string StoredProjectPath(string dir)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        var rel = Path.GetRelativePath(Folder, full);
        return rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? full : rel;
    }

    /// <summary>
    /// Dossier du projet créé, sur ce poste : chemin relatif résolu dans la roadmap ; un chemin absolu écrit sur un
    /// autre poste (C:\Users\collègue\…\Roadmap\Projets\X) est retrouvé dans Projets. null si rien n'est noté.
    /// </summary>
    public string? ResolveProjectPath(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;
        if (!Path.IsPathRooted(stored)) return Path.Combine(Folder, stored);
        if (Directory.Exists(stored)) return stored;
        var marker = Path.DirectorySeparatorChar + "Projets" + Path.DirectorySeparatorChar;
        var i = stored.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (i >= 0)
        {
            var here = Path.Combine(ProjectsDir, stored[(i + marker.Length)..]);
            if (Directory.Exists(here)) return here;
        }
        return stored;
    }

    /// <summary>
    /// Dossier de la roadmap déduit du dossier de la base : SIA CHECKER\Base → SIA CHECKER\Roadmap ; la base d'essai
    /// (SIA CHECKER\DEV\Base) renvoie aussi à SIA CHECKER\Roadmap. Le premier qui contient un inventaire ou des
    /// réglages ; null sinon.
    /// </summary>
    public static string? Locate(string? baseFolder)
    {
        if (string.IsNullOrWhiteSpace(baseFolder)) return null;
        for (var dir = new DirectoryInfo(Path.TrimEndingDirectorySeparator(baseFolder)).Parent; dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Roadmap");
            if (File.Exists(Path.Combine(candidate, "inventaire.json")) || File.Exists(Path.Combine(candidate, "roadmap.json")))
                return candidate;
        }
        return null;
    }

    public RoadmapInventory? LoadInventory()
    {
        if (!File.Exists(InventoryFile)) return null;
        using var s = new FileStream(InventoryFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<RoadmapInventory>(s, Options);
    }

    /// <summary>
    /// Suivi de tous les projets connus. Une copie de conflit OneDrive (« &lt;clé&gt;-&lt;PC&gt;.json ») est
    /// signalée, et la version la plus avancée (révision, puis date d'écriture) est gardée.
    /// </summary>
    public Dictionary<string, RoadmapTrackState> LoadTracks(IEnumerable<string> keys)
    {
        var known = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
        var files = Directory.Exists(TrackDir) ? Directory.GetFiles(TrackDir, "*.json") : [];
        var byKey = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            var stem = Path.GetFileNameWithoutExtension(f);
            var key = known.Contains(stem) ? stem
                : known.Where(k => stem.StartsWith(k + "-", StringComparison.OrdinalIgnoreCase)).MaxBy(k => k.Length);
            if (key is null) continue;
            (byKey.TryGetValue(key, out var l) ? l : byKey[key] = []).Add(f);
        }
        var result = new Dictionary<string, RoadmapTrackState>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, list) in byKey)
        {
            var versions = list.Select(f => (File: f, Track: Read(f))).Where(v => v.Track is not null).ToList();
            if (versions.Count == 0) continue;
            var best = versions.OrderByDescending(v => v.Track!.Revision).ThenByDescending(v => File.GetLastWriteTimeUtc(v.File)).First();
            result[key] = new RoadmapTrackState(best.Track!, list.Count > 1);
        }
        return result;
    }

    public RoadmapTrack ReadTrack(string key) => Read(TrackFile(key)) ?? new RoadmapTrack();

    private static RoadmapTrack? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<RoadmapTrack>(s, Options);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Change le suivi d'un projet : relu juste avant d'écrire ; si sa révision n'est plus celle que l'utilisateur a vue,
    /// rien n'est écrit (quelqu'un d'autre l'a changé entre-temps). <paramref name="change"/> renvoie une raison de refus,
    /// ou null pour écrire.
    /// </summary>
    public RoadmapWrite Update(string key, int seenRevision, string me, Func<RoadmapTrack, string?> change, string note = "")
    {
        var current = ReadTrack(key);
        if (current.Revision != seenRevision)
            return new(current, $"le projet a été modifié entre-temps{(current.PrisPar is { } p ? $" (en traitement par {p})" : "")} : la liste est relue.");
        var before = current.Etat;
        if (change(current) is { } refused) return new(current, refused);
        current.Revision++;
        if (current.Etat != before || note.Length > 0)
            current.Historique.Add(new RoadmapEvent { Etat = current.Etat, Par = me, Date = DateTime.Now, Note = note });
        try
        {
            Directory.CreateDirectory(TrackDir);
            var tmp = TrackFile(key) + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(current, Options));
            File.Move(tmp, TrackFile(key), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(ReadTrack(key), $"suivi non enregistré ({ex.Message}).");
        }
        return new(current, null);
    }

    // ------------------------------------------------------------------ équipe

    public List<RoadmapMember> LoadTeam()
    {
        if (!Directory.Exists(TeamDir)) return [];
        var team = new List<RoadmapMember>();
        foreach (var f in Directory.GetFiles(TeamDir, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<RoadmapMember>(File.ReadAllText(f), Options) is { Id.Length: > 0 } m) team.Add(m);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { /* fichier en cours de synchro */ }
        }
        return [.. team.GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).OrderBy(m => m.Nom, StringComparer.CurrentCulture)];
    }

    /// <summary>Inscrit l'utilisateur dans l'équipe (une fois par jour au plus) : il devient assignable.</summary>
    public void Register(RoadmapMember me)
    {
        var file = Path.Combine(TeamDir, me.Id + ".json");
        try
        {
            if (File.Exists(file) && File.GetLastWriteTime(file).Date == DateTime.Today) return;
            Directory.CreateDirectory(TeamDir);
            me.Vu = DateTime.Now;
            File.WriteAllText(file, JsonSerializer.Serialize(me, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* dossier en lecture seule : pas assignable */ }
    }

    /// <summary>L'utilisateur Windows : login (« prenom.nom ») et nom affiché tiré du login (« Prénom Nom »).</summary>
    public static RoadmapMember CurrentUser()
    {
        var login = Environment.UserName.ToLowerInvariant();
        var name = string.Join(' ', login.Split(['.', '_', '-'], StringSplitOptions.RemoveEmptyEntries)
                                         .Select(p => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(p)));
        return new RoadmapMember { Id = login, Nom = name.Length > 0 ? name : login };
    }
}

/// <summary>Règles du suivi (testables sans fichiers) : ce que chaque action change, ou pourquoi elle est refusée.</summary>
public static class RoadmapRules
{
    public static string? Take(RoadmapTrack t, string me, string? meName = null)
    {
        if (t.Etat == RoadmapStatus.InProgress && t.PrisPar is { } other && !string.Equals(other, me, StringComparison.OrdinalIgnoreCase))
            return $"en traitement par {other}.";
        if (t.Etat == RoadmapStatus.InProgress) return null;     // déjà à moi : rien ne change, pas de refus
        t.Etat = RoadmapStatus.InProgress;
        t.PrisPar = me;
        t.Depuis = DateTime.Now;
        return null;
    }

    /// <summary>
    /// Libérer (ou rouvrir) : le projet repasse « À traiter », libre pour soi plus tard ou pour quelqu'un d'autre. Le
    /// projet déjà créé reste noté (<see cref="RoadmapTrack.Projet"/>) : celui qui le reprend repart de là. Une
    /// assignation à soi-même tombe avec.
    /// </summary>
    public static string? Release(RoadmapTrack t, string me)
    {
        t.Etat = RoadmapStatus.ToDo;
        t.PrisPar = null;
        if (string.Equals(t.AssigneA, me, StringComparison.OrdinalIgnoreCase)) t.AssigneA = null;
        t.Depuis = DateTime.Now;
        return null;
    }

    public static string? Done(RoadmapTrack t, string me)
    {
        t.Etat = RoadmapStatus.Done;
        t.PrisPar ??= me;
        t.Depuis = DateTime.Now;
        return null;
    }

    public static string? Discard(RoadmapTrack t, string me, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return "indiquez pourquoi le projet est écarté.";
        t.Etat = RoadmapStatus.Discarded;
        t.Raison = reason.Trim();
        t.PrisPar = null;
        t.Depuis = DateTime.Now;
        return null;
    }

    public static string? Assign(RoadmapTrack t, string? who)
    {
        t.AssigneA = string.IsNullOrWhiteSpace(who) ? null : who;
        return null;
    }
}
