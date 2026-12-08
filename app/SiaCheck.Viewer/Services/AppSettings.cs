namespace SiaCheck.Viewer.Services;

public sealed class RecentProject
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime LastAnalysis { get; set; }
    public int IssueCount { get; set; }
}

/// <summary>
/// Identité HRS d'un projet, écrite dans InfosProjet du MDP : l'ID relie les tables, la typologie et le canton servent à
/// le sélectionner dans le benchmark (fiche « Identité du projet », ProjectIdentity).
/// </summary>
public sealed class MdpProject
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Canton { get; set; } = "";
    public string Commune { get; set; } = "";
    /// <summary>Rue et numéro (« Avenue de Morges 26, 1004 Lausanne ») : place le projet exactement sur la carte du dashboard.</summary>
    public string Adresse { get; set; } = "";
    /// <summary>« Catégorie d'ouvrage » du MDP, appelée typologie dans l'application.</summary>
    public string Typologie { get; set; } = "";
    public string Intervention { get; set; } = "";
    public string Phase { get; set; } = "";
    /// <summary>Forme des bâtiments, texte du MDP (BuildingShapes) : « Rectangle compact » ou « A : Carré ; B : En L ».</summary>
    public string Forme { get; set; } = "";
    /// <summary>Qui a renseigné la forme : « saisie » ou « IA » ; l'IA ne remplace une saisie qu'avec l'accord de l'utilisateur.</summary>
    public string FormeOrigine { get; set; } = "";
    /// <summary>Groupe d'utilisateurs (V6) : version HTML du benchmark où le projet est diffusé (ProjectIdentity.UserGroups).</summary>
    public string Groupe { get; set; } = "";
    /// <summary>Surface du terrain en m² (V6, partie 7) : prime sur la parcelle du cadastre (projet sur plusieurs parcelles…).</summary>
    public string Terrain { get; set; } = "";
    /// <summary>Bâtiments du projet, pour la fiche (une forme par bâtiment) : non enregistrés.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<string> Buildings { get; set; } = [];
}

public sealed class WindowPlacement
{
    /// <summary>null = jamais positionnée (fenêtre centrée). NaN ne se sérialise pas en JSON.</summary>
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; } = 1600;
    public double Height { get; set; } = 960;
    public bool Maximized { get; set; } = true;
}

public sealed class AppSettings
{
    public const int MaxRecents = 8;

    public string Theme { get; set; } = AppTheme.DefaultId;
    public bool BalanceCollapsed { get; set; }
    /// <summary>Zone bilan sur l'onglet Ratios.</summary>
    public bool ShowRatios { get; set; }
    public double IssuesPanelWidth { get; set; } = 380;
    public WindowPlacement Window { get; set; } = new();
    public List<RecentProject> Recents { get; set; } = [];
    /// <summary>Dossier des tableaux MDP de la base du benchmark ; vide tant qu'il n'a pas été choisi.</summary>
    public string BenchmarkFolder { get; set; } = "";
    /// <summary>Dossier de la roadmap d'intégration (V8) ; vide : déduit du dossier de la base (SIA CHECKER\Roadmap).</summary>
    public string RoadmapFolder { get; set; } = "";
    /// <summary>Dossier des projets générés depuis l'IFC (V4) ; vide : Documents\SIA Check - projets generes.</summary>
    public string GenerationFolder { get; set; } = "";
    /// <summary>Calque « Maquette IFC » d'un projet généré, retenu d'une ouverture à l'autre.</summary>
    public bool ShowIfcContext { get; set; }
    /// <summary>ID et nom HRS de chaque projet (clé : dossier normalisé), demandés à l'export MDP.</summary>
    public Dictionary<string, MdpProject> MdpProjects { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public MdpProject? FindMdpProject(string path) => MdpProjects.GetValueOrDefault(Normalize(path));
    public void SetMdpProject(string path, MdpProject project) => MdpProjects[Normalize(path)] = project;

    public void Touch(string path, string name, DateTime analysis, int issueCount)
    {
        // « C:/…/L OREE » et « C:\…\L OREE\ » sont le même projet (ligne de commande ou dialogue d'ouverture)
        path = Normalize(path);
        Recents.RemoveAll(r => string.Equals(Normalize(r.Path), path, StringComparison.OrdinalIgnoreCase));
        Recents.Insert(0, new RecentProject { Path = path, Name = name, LastAnalysis = analysis, IssueCount = issueCount });
        if (Recents.Count > MaxRecents) Recents.RemoveRange(MaxRecents, Recents.Count - MaxRecents);
    }

    /// <summary>Nouveau dossier du projet (fiche projet) : il garde sa place dans les récents et son identité.</summary>
    public void Move(string oldPath, string newPath)
    {
        oldPath = Normalize(oldPath);
        newPath = Normalize(newPath);
        Recents.RemoveAll(r => string.Equals(Normalize(r.Path), newPath, StringComparison.OrdinalIgnoreCase));
        foreach (var r in Recents.Where(r => string.Equals(Normalize(r.Path), oldPath, StringComparison.OrdinalIgnoreCase)))
            r.Path = newPath;
        if (MdpProjects.Remove(oldPath, out var identity)) MdpProjects[newPath] = identity;
    }

    /// <summary>Projet créé avant sa première analyse : il apparaît dans les projets actifs dès sa création.</summary>
    public void AddIfMissing(string path, string name)
    {
        path = Normalize(path);
        if (Recents.Any(r => string.Equals(Normalize(r.Path), path, StringComparison.OrdinalIgnoreCase))) return;
        Recents.Insert(0, new RecentProject { Path = path, Name = name });
        if (Recents.Count > MaxRecents) Recents.RemoveRange(MaxRecents, Recents.Count - MaxRecents);
    }

    /// <summary>Retire le projet des récents et oublie son identité MDP.</summary>
    public void Forget(string path)
    {
        path = Normalize(path);
        Recents.RemoveAll(r => string.Equals(Normalize(r.Path), path, StringComparison.OrdinalIgnoreCase));
        MdpProjects.Remove(path);
    }

    private static string Normalize(string path) =>
        System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));

    public static AppSettings Load(AppPaths paths) => JsonFile.ReadOrDefault<AppSettings>(paths.SettingsFile);
    public void Save(AppPaths paths) => JsonFile.Write(paths.SettingsFile, this);
}
