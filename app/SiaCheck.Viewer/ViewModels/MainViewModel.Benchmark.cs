using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SiaCheck.Viewer.Models;
using SiaCheck.Viewer.Services;

namespace SiaCheck.Viewer.ViewModels;

/// <summary>Un MDP de la base sur l'accueil, avec son empreinte de fiabilité (un segment par contrôle du moteur).</summary>
public sealed class BenchmarkItem(BenchmarkProject p)
{
    /// <summary>Contrôles qui décident de l'entrée dans les références (benchmark.REQUIS).</summary>
    public static readonly IReadOnlySet<string> Required = new HashSet<string> { "coherence", "plausible" };

    public BenchmarkProject Project { get; } = p;
    /// <summary>Clé du projet dans la base (ID HRS, sinon tirée du nom du fichier) : relie la ligne à la page du projet.</summary>
    public string Id { get; } = p.Id;
    /// <summary>ID projet HRS affiché, vide s'il n'y en a pas (facultatif depuis la V8).</summary>
    public string IdHrs { get; } = p.IdHrs;
    /// <summary>Typologie (catégorie d'ouvrage) en libellé court ; « Non identifié » sans typologie.</summary>
    public string Typologie { get; } = ProjectIdentity.Short(p.Info("categorie"));
    public bool IsIdentified { get; } = !string.IsNullOrWhiteSpace(p.Info("categorie"));
    public string Name { get; } = p.Name;
    public string Canton { get; } = p.Info("canton") ?? "—";
    public bool IsReliable { get; } = p.Reliable;
    /// <summary>Une case par contrôle, dans l'ordre du moteur : pleine = présent. Le détail est sur la page du MDP.</summary>
    public IReadOnlyList<bool> Fingerprint { get; } = p.Checks.Select(c => c.Ok).ToList();

    /// <summary>
    /// La vraie raison d'un écart, du plus élémentaire au plus fin : surfaces absentes, puis SP &lt; SN, puis part de
    /// construction hors de la fourchette plausible (trop haute : nettes incomplètes ; trop basse : SP incomplète).
    /// </summary>
    internal static string RejectReason(BenchmarkProject p)
    {
        var checks = p.Checks.ToDictionary(c => c.Id);
        bool Ok(string id) => !checks.TryGetValue(id, out var c) || c.Ok;     // contrôle absent : pas en cause
        string Detail(string id) => checks.TryGetValue(id, out var c) ? c.Detail : "";
        if (!Ok("brutes") && !Ok("nettes")) return "le MDP ne contient ni surfaces brutes (SP) ni surfaces nettes.";
        if (!Ok("brutes")) return "le MDP ne contient pas de surfaces brutes (SP) : impossible de comparer brut et net.";
        if (!Ok("nettes")) return "le MDP ne contient pas de surfaces nettes : impossible de comparer brut et net.";
        if (!Ok("coherence"))
            return $"la SP est inférieure à la SN ({Detail("coherence")}) : brut et net ne décrivent pas le même périmètre.";
        if (!Ok("plausible"))
        {
            var range = checks.TryGetValue("plausible", out var c) && c.Label.IndexOf("entre ", StringComparison.Ordinal) is >= 0 and var i
                ? c.Label[i..] : "dans la fourchette plausible";
            var m = System.Text.RegularExpressions.Regex.Match(Detail("plausible"), @"(\d+)\s*%");
            var why = !m.Success ? ""
                : int.Parse(m.Groups[1].Value) > 20 ? " : trop de construction, il manque probablement des surfaces nettes."
                : " : trop peu de construction, la SP est probablement incomplète.";
            return $"part de construction {Detail("plausible")}, attendue {range}{why}";
        }
        return "données incomplètes.";
    }
}

/// <summary>
/// Section Benchmark de l'accueil (plan de design, Évolution 3.0) : la base des MDP lue par le moteur
/// (<c>sia-check --benchmark</c>) et son état. Le moteur n'est relancé que si un MDP a changé depuis la dernière lecture.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>En dessous, le groupe de projets similaires est trop petit pour servir de référence (V3_PLAN §4.4).</summary>
    public const int MinReferenceProjects = 3;

    public ObservableCollection<BenchmarkItem> BenchmarkProjects { get; } = [];

    /// <summary>Page d'un MDP de la base (clic sur sa ligne) : identité à remplir en priorité, puis ce qui manque.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsHome), nameof(IsBaseDetail))] private MdpDetail? _baseDetail;
    public bool IsBaseDetail => BaseDetail is not null;

    // Tri de la liste de la base : clic sur un en-tête (même en-tête : sens inversé)
    private string _baseSortKey = "donnees";
    private bool _baseSortDescending = true;
    /// <summary>Flèche fine du tri, à côté de l'en-tête de la colonne triée ; vide pour les autres.</summary>
    public string SortArrowId => SortArrow("id");
    public string SortArrowName => SortArrow("nom");
    public string SortArrowTypologie => SortArrow("typologie");
    public string SortArrowCanton => SortArrow("canton");
    public string SortArrowData => SortArrow("donnees");
    private string SortArrow(string key) => key == _baseSortKey ? (_baseSortDescending ? "↓" : "↑") : "";
    public string BenchmarkFolderTooltip => HasBenchmarkFolder ? $"Changer le dossier de la base\n{BenchmarkFolder}" : "Choisir le dossier de la base";

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasBenchmarkFolder), nameof(BenchmarkEmptyMessage), nameof(BenchmarkFolderTooltip))]
    private string _benchmarkFolder = "";
    [ObservableProperty] private bool _isBenchmarkLoading;
    [ObservableProperty] private string? _benchmarkActivity;
    [ObservableProperty] private string? _benchmarkError;
    partial void OnBenchmarkErrorChanged(string? value) { if (value is not null) PublicationLog($"erreur de la base : {value}"); }

    /// <summary>
    /// Journal des lectures de la base et des publications HTML de ce poste (benchmark\publication.log, 200 lignes au
    /// plus) : qui a republié quoi, et pourquoi une version n'a pas suivi la base.
    /// </summary>
    private void PublicationLog(string line)
    {
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(_paths.BenchmarkFile)!, "publication.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var lines = File.Exists(path) ? File.ReadAllLines(path).TakeLast(199).ToList() : [];
            lines.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}");
            File.WriteAllLines(path, lines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // journal indisponible : sans conséquence
        }
    }
    [ObservableProperty] private string? _benchmarkSummary;
    [ObservableProperty] private string? _benchmarkWarning;
    [ObservableProperty] private string? _benchmarkEmptyMessage;

    /// <summary>Écran Dashboard affiché (page HTML dans WebView2, docs/DESIGN_PLAN.md Évolution 3.1).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsHome), nameof(IsReviewing), nameof(CloseDashboardTooltip))]
    private bool _isDashboard;
    /// <summary>
    /// « Mon projet » venu de SIA Check : le projet ouvert lu par le moteur (sia-check --benchmark-projet), au format d'un
    /// projet du benchmark ; null quand le dashboard est ouvert depuis l'accueil (la page reprend alors la saisie).
    /// </summary>
    public string? MyProjectJson { get; private set; }
    public string CloseDashboardTooltip => HasDocument ? $"Retour au projet « {ProjectName} »" : "Retour à l'accueil";
    /// <summary>Change à chaque lecture de la base : la vue recharge alors la page.</summary>
    [ObservableProperty] private int _dashboardVersion;
    /// <summary>Le dashboard ne peut pas s'afficher (composant WebView2 absent) : dit pourquoi et comment corriger.</summary>
    [ObservableProperty] private string? _dashboardError;

    public string BenchmarkFile => _paths.BenchmarkFile;
    /// <summary>Fiche d'identité transmise au moteur (--identite) : régénérée à chaque usage.</summary>
    private string IdentityFile => Path.Combine(Path.GetDirectoryName(_paths.BenchmarkFile)!, "identite.json");
    private BenchmarkData? _benchmarkData;
    /// <summary>Listes de la fiche Identité : celles du gabarit transmises par le moteur, sinon la copie livrée.</summary>
    internal IdentityLists IdentityLists => IdentityLists.From(_benchmarkData?.Lists);
    public string DashboardTheme => AppTheme.Find(_settings.Theme).DashboardId;

    public bool HasBenchmarkFolder => BenchmarkFolder.Length > 0;
    /// <summary>Base à relire : un MDP a changé, ou le moteur est plus récent que la dernière lecture (comme une analyse).</summary>
    private bool IsBenchmarkStale => HasBenchmarkFolder && Directory.Exists(BenchmarkFolder) &&
                                     (BenchmarkBase.IsStale(BenchmarkFolder, _paths.BenchmarkFile) ||
                                      _engine is not null && File.GetLastWriteTime(_paths.BenchmarkFile) < _engine.EngineModified);

    private void InitBenchmark()
    {
        BenchmarkFolder = _settings.BenchmarkFolder;
        ShowBenchmark(BenchmarkBase.Load(_paths.BenchmarkFile));
        _ = InitBenchmarkAsync();
    }

    /// <summary>Maquettes 3D manquantes ou en retard écrites d'abord : la base relue les annonce au dashboard.</summary>
    private async Task InitBenchmarkAsync()
    {
        await SyncBaseModelsAsync();
        var stale = IsBenchmarkStale;
        PublicationLog($"ouverture : base {BenchmarkFolder}, {(stale ? "modifiée, relue" : "inchangée")}");
        if (stale) { await RefreshBenchmarkAsync(); return; }
        // base inchangée, mais l'app a peut-être changé de version (pages du dashboard) : les versions HTML sont
        // reconstruites, et seule une version différente de celle publiée est réécrite (empreinte)
        if (IsBenchmarkLoading || !File.Exists(_paths.BenchmarkFile)) return;
        IsBenchmarkLoading = true;
        try { await PublishBenchmarkHtmlAsync(File.Exists(_paths.AddressRegisterFile) ? _paths.AddressRegisterFile : null); }
        finally { IsBenchmarkLoading = false; BenchmarkActivity = null; }
    }

    /// <summary>
    /// Maquettes 3D web de la base (docs/V5_PLAN.md, partie 2) : pour chaque projet de ce poste dont le MDP est dans la
    /// base (même ID HRS, sinon même nom), la maquette MAQ-&lt;clé&gt;.json.gz est écrite à côté si elle manque ou si l'analyse est plus récente.
    /// Le nombre de maquettes écrites ; une maquette impossible à écrire n'empêche pas la lecture de la base.
    /// </summary>
    private async Task<int> SyncBaseModelsAsync()
    {
        if (!HasBenchmarkFolder || !Directory.Exists(BenchmarkFolder)) return 0;
        var folder = BenchmarkFolder;
        // projet de la base de même ID HRS, sinon de même nom (V8 : l'ID est facultatif) ; la maquette porte sa clé
        var todo = _settings.MdpProjects
            .Select(kv => (kv.Key, Base: BenchmarkBase.Find(_benchmarkData, kv.Value.Id, kv.Value.Name)))
            .Where(x => x.Base is not null)
            .Select(x => (Analysis: _paths.AnalysisFile(x.Key), Model: Path.Combine(folder, WebModel.FileName(x.Base!.Id)), Id: x.Base!.Id))
            .Where(x => File.Exists(x.Analysis) &&
                        (!File.Exists(x.Model) || File.GetLastWriteTime(x.Model) < File.GetLastWriteTime(x.Analysis)))
            .ToList();
        if (todo.Count == 0) return 0;
        var previous = BenchmarkActivity;
        BenchmarkActivity = $"Maquettes 3D de la base ({todo.Count})…";
        var written = 0;
        foreach (var (analysis, model, id) in todo)
            if (await Task.Run(() => TryWriteModel(analysis, model, id))) written++;
        BenchmarkActivity = previous;
        return written;
    }

    private const string AddressRegisterUrl = "https://data.geo.admin.ch/ch.swisstopo.amtliches-gebaeudeadressverzeichnis/" +
                                              "amtliches-gebaeudeadressverzeichnis_ch/amtliches-gebaeudeadressverzeichnis_ch_2056.csv.zip";
    /// <summary>Une adresse vient d'être saisie : le registre est à télécharger à la prochaine lecture de la base.</summary>
    private bool _addressWanted;

    /// <summary>
    /// Registre des adresses de swisstopo (carte du benchmark, partie 3) : téléchargé une fois sur ce poste dès qu'un projet
    /// de la base a une adresse, puis indexé hors ligne par le moteur. Sans réseau, les projets restent au centre de leur
    /// commune et le téléchargement est retenté à la lecture suivante. Le chemin du registre, ou null.
    /// </summary>
    private async Task<string?> EnsureAddressRegisterAsync()
    {
        var path = _paths.AddressRegisterFile;
        if (File.Exists(path)) return path;
        var wanted = _addressWanted || (_benchmarkData?.Projects.Any(p => !string.IsNullOrWhiteSpace(p.Info("adresse"))) ?? false);
        if (!wanted) return null;
        var previous = BenchmarkActivity;
        BenchmarkActivity = "Téléchargement du registre des adresses de swisstopo (~140 Mo, une seule fois)…";
        var tmp = path + ".part";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(20) };
            using (var src = await http.GetStreamAsync(AddressRegisterUrl))
            using (var dst = File.Create(tmp))
                await src.CopyToAsync(dst);
            File.Move(tmp, path, overwrite: true);
            _addressWanted = false;
            return path;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException or TaskCanceledException
                                       or UnauthorizedAccessException)
        {
            if (File.Exists(tmp)) File.Delete(tmp);
            _shell.Notify("Registre des adresses non téléchargé (réseau ?) : les projets restent au centre de leur commune sur la carte.",
                          isError: true);
            return null;
        }
        finally
        {
            BenchmarkActivity = previous;
        }
    }

    private static bool TryWriteModel(string analysis, string model, string id)
    {
        try
        {
            WebModel.Write(ViewerDocument.Load(analysis), id, model);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                                       or InvalidDataException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Module de la page ouvert d'emblée : « sig » (Données SIG, docs/V6_PLAN.md partie 8), sinon le benchmark.</summary>
    public string DashboardModule { get; private set; } = "";
    public string DashboardTitle => DashboardModule == SigModule ? "Données SIG" : "Benchmark";
    private const string SigModule = "sig";

    /// <summary>Module affiché par la page (message « module:… ») : le titre de l'écran suit, la page n'est pas rechargée.</summary>
    public void ShowDashboardModule(string module) => SetDashboardModule(module == SigModule ? SigModule : "");

    private void SetDashboardModule(string module)
    {
        DashboardModule = module;
        OnPropertyChanged(nameof(DashboardModule));
        OnPropertyChanged(nameof(DashboardTitle));
    }

    [RelayCommand(CanExecute = nameof(CanOpenBenchmark))]
    private void OpenBenchmark()
    {
        HomeError = null;
        MyProjectJson = null;
        SetDashboardModule("");
        IsDashboard = true;
    }

    /// <summary>Module Données SIG : la carte de toute la base, les fiches SIG et leurs filtres (même page que le benchmark).</summary>
    [RelayCommand(CanExecute = nameof(CanOpenBenchmark))]
    private void OpenSigModule()
    {
        HomeError = null;
        MyProjectJson = null;
        SetDashboardModule(SigModule);
        IsDashboard = true;
    }

    /// <summary>Quitte le dashboard : retour au projet ouvert s'il y en a un, sinon à l'accueil.</summary>
    [RelayCommand]
    private void CloseDashboard()
    {
        IsDashboard = false;
        if (!HasDocument) GoHome();
    }

    /// <summary>
    /// Le projet ouvert, corrections comprises, comparé aux projets similaires de la base : le moteur relit le .tgm comme
    /// pour l'export MDP (toujours à jour, sans réanalyse), puis le dashboard s'ouvre sur « Mon projet ».
    /// </summary>
    [RelayCommand]
    private async Task CompareToBenchmarkAsync()
    {
        if (ProjectDir is null || _engine is null || Document is null || IsBenchmarkLoading) return;
        if (!HasBenchmarkFolder || BenchmarkProjects.Count == 0)
        {
            _shell.Notify("Base du benchmark vide : choisissez son dossier depuis l'accueil.", isError: true);
            return;
        }
        var json = Path.Combine(Path.GetDirectoryName(_paths.BenchmarkFile)!, "mon-projet.json");
        MyProjectJson = null;
        SetDashboardModule("");
        IsDashboard = true;
        IsBenchmarkLoading = true;
        BenchmarkActivity = $"Lecture des surfaces de « {ProjectName} »…";
        try
        {
            var r = await _engine.BenchmarkProjectAsync(ProjectDir, json, ProjectName, CurrentEngineInputs(ProjectDir), CancellationToken.None);
            if (!r.Succeeded)
            {
                _shell.Notify(r.ErrorMessage ?? "Lecture du projet impossible.", isError: true);
                return;
            }
            MyProjectJson = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(json))?["projet"]?.ToJsonString();
            DashboardVersion++;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException
                                       or System.Text.Json.JsonException)
        {
            _shell.Notify(ex.Message, isError: true);
        }
        finally
        {
            IsBenchmarkLoading = false;
            BenchmarkActivity = null;
        }
    }

    private bool CanOpenBenchmark() => BenchmarkProjects.Count > 0;

    // ------------------------------------------------------------------ versions HTML partagées (docs/V6_PLAN.md)

    /// <summary>
    /// Dossier de la version HTML d'un groupe d'utilisateurs : « Benchmark &lt;groupe&gt; », à côté du dossier de la base
    /// (même bibliothèque SharePoint, synchronisée chez chaque utilisateur de l'app). Les droits se gèrent sur ce dossier.
    /// </summary>
    internal static string PublicationFolder(string baseFolder, string group) =>
        Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseFolder)))!, $"Benchmark {group}");

    /// <summary>La version complète, celle qu'ouvre le bouton « Version HTML ».</summary>
    public string BenchmarkHtmlFile => Path.Combine(PublicationFolder(BenchmarkFolder, ProjectIdentity.FullGroup), StandaloneDashboard.DefaultFileName);

    /// <summary>
    /// Les versions HTML partagées, une par groupe d'utilisateurs, refaites sur la base qui vient d'être lue : la version
    /// complète depuis benchmark.json, les autres recalculées par le moteur sur les seuls projets de leur groupe. Une
    /// version inchangée n'est pas réécrite (empreinte). Appelée après chaque lecture de la base : ajout, republication,
    /// identité, relecture, ouverture de l'app quand un autre utilisateur a modifié la base. Une erreur est signalée sans
    /// bloquer la lecture.
    /// </summary>
    private async Task PublishBenchmarkHtmlAsync(string? addresses)
    {
        if (_engine is null || !HasBenchmarkFolder || !File.Exists(_paths.BenchmarkFile)) return;
        var pages = Path.Combine(AppContext.BaseDirectory, "dashboard");
        var folder = BenchmarkFolder;
        var written = new List<string>();
        foreach (var group in ProjectIdentity.UserGroups)
        {
            BenchmarkActivity = $"Version HTML « {group} »…";
            var json = _paths.BenchmarkFile;
            if (group != ProjectIdentity.FullGroup)
            {
                json = Path.Combine(Path.GetDirectoryName(_paths.BenchmarkFile)!, $"benchmark-{group}.json");
                var r = await _engine.BenchmarkAsync(folder, json, addresses, CancellationToken.None, group);
                if (!r.Succeeded)
                {
                    _shell.Notify($"Version HTML « {group} » non mise à jour : {r.ErrorMessage ?? "lecture de la base impossible."}", isError: true);
                    PublicationLog($"version {group} : moteur en échec {r.ErrorMessage}");
                    continue;
                }
            }
            var output = Path.Combine(PublicationFolder(folder, group), StandaloneDashboard.DefaultFileName);
            try
            {
                var done = await Task.Run(() => StandaloneDashboard.Export(pages, json, folder, output, group));
                if (done.Written) written.Add($"{group} ({done.Projects} projet{S(done.Projects)})");
                PublicationLog($"version {group} : {done.Projects} projets, {(done.Written ? "publiée" : "inchangée")} -> {output}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                _shell.Notify($"Version HTML « {group} » non mise à jour : {ex.Message}", isError: true);
                PublicationLog($"version {group} : échec ({ex.GetType().Name}) {ex.Message}");
            }
        }
        if (written.Count > 0) _shell.Notify($"Versions HTML mises à jour : {string.Join(", ", written)}.");
    }

    /// <summary>
    /// Ouvre la version HTML complète partagée dans le navigateur par défaut ; elle est publiée d'abord si elle manque
    /// (première fois, dossier vidé).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenBenchmark))]
    private async Task OpenBenchmarkHtmlAsync()
    {
        if (!File.Exists(_paths.BenchmarkFile)) { _shell.Notify("La base n'a pas encore été lue : relisez-la d'abord.", isError: true); return; }
        var path = BenchmarkHtmlFile;
        try
        {
            if (!File.Exists(path) && !IsBenchmarkLoading)
            {
                IsBenchmarkLoading = true;
                try { await PublishBenchmarkHtmlAsync(File.Exists(_paths.AddressRegisterFile) ? _paths.AddressRegisterFile : null); }
                finally { IsBenchmarkLoading = false; BenchmarkActivity = null; }
            }
            if (File.Exists(path)) _shell.OpenFile(path);
            else _shell.Notify($"Version HTML introuvable : {path}", isError: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _shell.Notify($"La version HTML n'a pas pu s'ouvrir : {ex.Message}", isError: true);
        }
    }

    /// <summary>Liste de la base dans l'ordre choisi ; à égalité, fiables d'abord puis par ID.</summary>
    private void FillBenchmarkProjects()
    {
        BenchmarkProjects.Clear();
        if (_benchmarkData is null) return;
        static string Num(string id) => id.PadLeft(12, '0');     // « 1023 » avant « 1714 », comme des nombres
        var items = _benchmarkData.Projects.Select(p => new BenchmarkItem(p));
        Func<BenchmarkItem, IComparable> key = _baseSortKey switch
        {
            "id" => i => i.IdHrs.Length > 0 ? Num(i.IdHrs) : "\uffff" + i.Name,     // sans ID HRS en fin de liste
            "nom" => i => i.Name,
            "typologie" => i => i.IsIdentified ? i.Typologie : "\uffff",       // non identifiés en fin de liste
            "canton" => i => i.Canton == "—" ? "\uffff" : i.Canton,
            _ => i => (i.IsReliable ? 1 : 0) + i.Project.Score,
        };
        var sorted = _baseSortDescending ? items.OrderByDescending(key, Comparer<IComparable>.Create(Compare))
                                         : items.OrderBy(key, Comparer<IComparable>.Create(Compare));
        foreach (var i in sorted.ThenByDescending(i => i.IsReliable).ThenBy(i => Num(i.IdHrs))) BenchmarkProjects.Add(i);
        foreach (var h in new[] { nameof(SortArrowId), nameof(SortArrowName), nameof(SortArrowTypologie), nameof(SortArrowCanton), nameof(SortArrowData) })
            OnPropertyChanged(h);
    }

    private static int Compare(IComparable? a, IComparable? b) =>
        a is string sa && b is string sb ? string.Compare(sa, sb, StringComparison.CurrentCultureIgnoreCase) : Comparer<IComparable>.Default.Compare(a!, b!);

    [RelayCommand]
    private void SortBase(string key)
    {
        _baseSortDescending = key == _baseSortKey ? !_baseSortDescending : key == "donnees";
        _baseSortKey = key;
        FillBenchmarkProjects();
    }

    [RelayCommand]
    private void OpenBaseDetail(BenchmarkItem item) => BaseDetail = new MdpDetail(item);

    [RelayCommand]
    private void CloseBaseDetail() => BaseDetail = null;

    /// <summary>MDP modifié à la main (Excel) : relit la base ; la page reprend le même fichier.</summary>
    [RelayCommand]
    private Task ReloadBaseDetailAsync() => RefreshBenchmarkAsync();

    [RelayCommand]
    private void OpenBaseMdp()
    {
        if (BaseDetail is null || !HasBenchmarkFolder) return;
        var path = Path.Combine(BenchmarkFolder, BaseDetail.File);
        if (File.Exists(path)) _shell.OpenFile(path);
        else _shell.Notify($"Fichier introuvable : {path}", isError: true);
    }

    [RelayCommand]
    private async Task ChooseBenchmarkFolderAsync()
    {
        var dir = _shell.PickFolder("Dossier des tableaux MDP de la base du benchmark", HasBenchmarkFolder ? BenchmarkFolder : null);
        if (dir is null) return;
        BenchmarkFolder = dir;
        _settings.BenchmarkFolder = dir;
        _settings.Save(_paths);
        await RefreshBenchmarkAsync();
    }

    [RelayCommand]
    private async Task RefreshBenchmarkAsync()
    {
        if (!HasBenchmarkFolder || IsBenchmarkLoading) return;
        if (_engine is null)
        {
            BenchmarkError = "Moteur d'analyse introuvable : la base ne peut pas être lue.";
            return;
        }
        if (!Directory.Exists(BenchmarkFolder))
        {
            BenchmarkError = $"Dossier de la base introuvable : {BenchmarkFolder}. Choisissez-le à nouveau.";
            return;
        }
        IsBenchmarkLoading = true;
        try
        {
            await SyncBaseModelsAsync();
            var addresses = await EnsureAddressRegisterAsync();
            BenchmarkActivity = "Lecture de la base…";
            // contexte SIG collecté au passage pour les projets qui n'en ont pas (ajout, autre utilisateur, rattrapage)
            var r = await _engine.BenchmarkAsync(BenchmarkFolder, _paths.BenchmarkFile, addresses, CancellationToken.None, sig: true);
            if (!r.Succeeded)
            {
                BenchmarkError = r.ErrorMessage ?? "Lecture de la base impossible.";
                return;
            }
            ShowBenchmark(BenchmarkBase.Load(_paths.BenchmarkFile));
            // Adresses apparues à cette lecture (MDP saisi ailleurs, base d'un autre utilisateur) : le registre n'avait pas
            // été demandé, la base lue d'abord. Il est téléchargé, puis la base relue pour placer les projets à leur adresse.
            if (addresses is null && await EnsureAddressRegisterAsync() is { } register)
            {
                addresses = register;
                BenchmarkActivity = "Lecture de la base (adresses)…";
                r = await _engine.BenchmarkAsync(BenchmarkFolder, _paths.BenchmarkFile, addresses, CancellationToken.None, sig: true);
                if (r.Succeeded) ShowBenchmark(BenchmarkBase.Load(_paths.BenchmarkFile));
            }
            ReportSig(r.Log);
            // versions HTML partagées : toujours le reflet de la base (V6)
            await PublishBenchmarkHtmlAsync(addresses);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            BenchmarkError = ex.Message;
        }
        finally
        {
            IsBenchmarkLoading = false;
            BenchmarkActivity = null;
        }
    }

    /// <summary>Collecte SIG de cette lecture (ligne « SIG : … » du moteur) : journalisée ; reportée faute de réseau, signalée.</summary>
    private void ReportSig(string log)
    {
        var line = log.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("SIG :", StringComparison.Ordinal));
        if (line is null) return;
        PublicationLog(line);
        if (line.Contains("reportée", StringComparison.Ordinal))
            _shell.Notify($"Données SIG : collecte reportée, geo.admin.ch injoignable. Elle reprendra à la prochaine lecture de la base. ({line})",
                          isError: true);
    }

    private void ShowBenchmark(BenchmarkData? data)
    {
        _benchmarkData = data;
        BenchmarkProjects.Clear();
        OpenBenchmarkCommand.NotifyCanExecuteChanged();
        OpenSigModuleCommand.NotifyCanExecuteChanged();
        OpenBenchmarkHtmlCommand.NotifyCanExecuteChanged();
        BenchmarkError = null;
        BenchmarkWarning = null;
        BenchmarkSummary = null;
        BenchmarkEmptyMessage = !HasBenchmarkFolder ? null
            : !BenchmarkBase.MdpFiles(BenchmarkFolder).Any()
                ? "Aucun fichier MDP-*.xlsx dans ce dossier. Exportez un MDP depuis un projet traité, ou choisissez un autre dossier."
                : null;
        if (data is null || !HasBenchmarkFolder)
        {
            BaseDetail = null;
            return;
        }
        FillBenchmarkProjects();
        // Page d'un MDP ouverte : elle suit la relecture (même fichier), ou se ferme s'il a disparu
        if (BaseDetail is { } open)
        {
            var same = BenchmarkProjects.FirstOrDefault(i => i.Project.File == open.File)
                       ?? BenchmarkProjects.FirstOrDefault(i => i.Id == open.Item.Id);
            BaseDetail = same is null ? null : new MdpDetail(same);
        }
        var reliable = data.Projects.Count(p => p.Reliable);
        if (data.Projects.Count > 0)
            BenchmarkSummary = $"{reliable} projet{S(reliable)} de référence sur {data.Projects.Count} · lue le {data.Generated:dd.MM.yyyy HH:mm}";
        if (data.Projects.Count > 0 && reliable < MinReferenceProjects)
            BenchmarkWarning = $"{reliable} projet{S(reliable)} de référence : trop peu pour comparer.";
        if (data.Errors.Count > 0)
            BenchmarkError = $"{data.Errors.Count} fichier{S(data.Errors.Count)} ignoré{S(data.Errors.Count)} : " + string.Join(" · ", data.Errors);
        OpenBenchmarkCommand.NotifyCanExecuteChanged();
        OpenSigModuleCommand.NotifyCanExecuteChanged();
        OpenBenchmarkHtmlCommand.NotifyCanExecuteChanged();
        DashboardVersion++;
    }

    /// <summary>
    /// Le MDP d'un projet traité, exporté directement dans la base (surfaces corrigées), puis la base relue. Un MDP du même
    /// ID déjà présent est remplacé : le moteur ne garde qu'un fichier par ID.
    /// </summary>
    [RelayCommand]
    private Task AddToBaseAsync(RecentItem recent) => AddProjectToBaseAsync(recent.Path, recent.Name, onValidation: false);

    /// <summary>
    /// Exporte le MDP du projet (surfaces corrigées, identité de la fiche) dans le dossier de la base, puis relit la base.
    /// <paramref name="onValidation"/> : appelé au passage en traité ; le projet reste traité si l'export n'a pas lieu,
    /// et chaque cas le dit (le bouton ⇥ de l'accueil permet de réessayer). true si le MDP est dans la base.
    /// </summary>
    internal async Task<bool> AddProjectToBaseAsync(string projectDir, string name, bool onValidation, bool republish = false)
    {
        // Messages : le nom de la fiche projet ; name (dossier) reste le repli de l'identité
        var label = _settings.FindMdpProject(projectDir)?.Name is { Length: > 0 } n ? n : name;
        var done = onValidation ? $"« {label} » passé en traité, " : "";
        void NotAdded(string why) => _shell.Notify($"{done}MDP non ajouté à la base : {why}" +
                                                   (onValidation ? " Réessayez avec ⇥ sur l'accueil." : ""), isError: true);
        if (_engine is null)
        {
            if (onValidation) NotAdded("moteur d'analyse introuvable.");
            return false;
        }
        if (IsBenchmarkLoading)
        {
            if (onValidation) NotAdded("la base est en cours de lecture.");
            return false;
        }
        if (!HasBenchmarkFolder)
        {
            await ChooseBenchmarkFolderAsync();
            if (!HasBenchmarkFolder)
            {
                if (onValidation) NotAdded("aucun dossier de base choisi.");
                return false;
            }
        }
        var hrs = await AskMdpProjectAsync(projectDir, name, IdentityMode.Base);
        if (hrs is null)
        {
            if (onValidation) NotAdded("l'identité du projet est incomplète.");
            return false;
        }
        // MDP du même projet déjà dans la base : même ID HRS, sinon même nom (V8 : le nom est la clé, l'ID facultatif)
        var same = BenchmarkBase.Find(_benchmarkData, hrs.Id, hrs.Name);
        if (BenchmarkBase.NameTaken(_benchmarkData, hrs.Name, same) is { } homonym)
        {
            NotAdded($"le nom « {hrs.Name} » est déjà celui de {homonym.File}" +
                     (homonym.IdHrs.Length > 0 ? $" (ID {homonym.IdHrs})" : "") + ". Renommez ce projet dans sa fiche projet.");
            return false;
        }
        var fresh = Path.Combine(BenchmarkFolder, BenchmarkBase.FileName(hrs.Id, hrs.Name));
        var existing = same is not null ? Path.Combine(BenchmarkFolder, same.File)
                       : (hrs.Id.Length > 0 ? BenchmarkBase.FindById(BenchmarkFolder, hrs.Id) : null) ?? (File.Exists(fresh) ? fresh : null);
        // Republier : remplacer son propre MDP est le but, pas de question
        if (existing is not null && !republish && !await _shell.ConfirmAsync($"Remplacer {Path.GetFileName(existing)} ?",
                $"La base contient déjà un MDP pour « {same?.Name ?? hrs.Name} »" + (hrs.Id.Length > 0 ? $" (ID {hrs.Id})" : "") +
                $". Il sera remplacé par celui de « {label} », exporté avec les surfaces corrigées.", "Remplacer", "Garder l'ancien"))
        {
            if (onValidation) _shell.Notify($"{done}le MDP déjà dans la base est gardé.");
            return false;
        }
        var path = existing ?? fresh;
        IsBenchmarkLoading = true;
        BenchmarkActivity = $"Export du MDP de « {label} » dans la base…";
        EngineRun r;
        try
        {
            r = await _engine.ExportMdpAsync(projectDir, path, null, hrs.Id, hrs.Name, CurrentEngineInputs(projectDir),
                                             CancellationToken.None, ProjectIdentity.WriteEngineFile(hrs, IdentityFile));
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            NotAdded(ex.Message);
            return false;
        }
        finally
        {
            IsBenchmarkLoading = false;
            BenchmarkActivity = null;
        }
        if (!r.Succeeded)
        {
            NotAdded(r.ErrorMessage ?? "export du MDP impossible.");
            return false;
        }
        // Maquette 3D web à côté du MDP, depuis la dernière analyse (sans elle, le dashboard n'a pas de vue 3D du projet)
        // nommée par la clé du MDP (ID HRS, sinon son nom de fichier) ; un ID ajouté change la clé : ses fichiers suivent
        var key = BenchmarkBase.Key(hrs.Id, Path.GetFileName(path));
        if (same is not null && same.Id != key) RenameKeyFiles(BenchmarkFolder, same.Id, key);
        var model = Path.Combine(BenchmarkFolder, WebModel.FileName(key));
        if (File.Exists(_paths.AnalysisFile(projectDir)) && !await Task.Run(() => TryWriteModel(_paths.AnalysisFile(projectDir), model, key)))
            _shell.Notify($"Maquette 3D de « {label} » non écrite dans la base : la vue 3D du dashboard manquera.", isError: true);
        _shell.Notify(republish ? $"« {label} » republié dans la base : {Path.GetFileName(path)}."
                      : $"{(onValidation ? done + "et ajouté" : $"« {label} » ajouté")} à la base : {Path.GetFileName(path)}.");
        if (hrs.Adresse.Length > 0) _addressWanted = true;     // adresse saisie : registre à télécharger pour la carte
        // MDP de la base à jour : un projet « Traité · modifié » redevient « Traité »
        if (_registry.StatusOf(projectDir) == ProjectStatus.DoneModified)
        {
            var record = _registry.SetStatus(projectDir, ProjectStatus.Done);
            if (ProjectDir is not null && ProjectFolder.Same(ProjectDir, projectDir)) ShowProjectStatus(record);
            FillRecents();
        }
        MarkRoadmapDone(projectDir);           // projet créé depuis la roadmap : il y passe « Traité »
        await RefreshBenchmarkAsync();
        return true;
    }

    /// <summary>Projet de la base d'une identité : même ID HRS, sinon même nom.</summary>
    private BenchmarkProject? BaseProject(string? id, string? name) => BenchmarkBase.Find(_benchmarkData, id, name);

    /// <summary>
    /// La clé d'un MDP a changé (ID HRS ajouté) : sa maquette et ses données SIG prennent la nouvelle, pour que le
    /// dashboard les retrouve sans tout refaire. Une cible déjà présente est gardée ; un échec n'empêche rien.
    /// </summary>
    private static void RenameKeyFiles(string folder, string oldKey, string newKey)
    {
        foreach (var (from, to) in new[] { (WebModel.FileName(oldKey), WebModel.FileName(newKey)), ($"SIG-{oldKey}.json", $"SIG-{newKey}.json") })
        {
            var a = Path.Combine(folder, from);
            var b = Path.Combine(folder, to);
            try { if (File.Exists(a) && !File.Exists(b)) File.Move(a, b); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Complète les champs vides d'une identité avec ce que porte le MDP de la base.</summary>
    private static void FillFromBase(MdpProject id, BenchmarkProject p)
    {
        static string Clean(string? v) => v is null ? "" : v.EndsWith(".0") ? v[..^2] : v;     // 53.0 -> 53 (Excel)
        if (id.Id.Length == 0) id.Id = p.IdHrs;
        if (id.Name.Length == 0) id.Name = p.Name;
        if (id.Canton.Length == 0) id.Canton = Clean(p.Info("canton"));
        if (id.Commune.Length == 0) id.Commune = Clean(p.Info("commune"));
        if (id.Adresse.Length == 0) id.Adresse = Clean(p.Info("adresse"));
        if (id.Typologie.Length == 0) id.Typologie = Clean(p.Info("categorie"));
        if (id.Intervention.Length == 0) id.Intervention = Clean(p.Info("intervention"));
        if (id.Phase.Length == 0) id.Phase = Clean(p.Info("phase"));
        if (id.Forme.Length == 0) { id.Forme = p.Shapes; id.FormeOrigine = p.Info("forme_origine") ?? ""; }
        if (id.Buildings.Count == 0) id.Buildings = p.Buildings;
        if (id.Groupe.Length == 0) id.Groupe = Clean(p.Info("groupe"));
        if (id.Terrain.Length == 0) id.Terrain = Clean(p.Info("terrain"));
    }

    /// <summary>
    /// Identité d'un MDP déjà dans la base, complétée ou corrigée depuis l'accueil : écrite dans sa feuille InfosProjet
    /// (le MDP fait foi), puis la base relue. Un ID HRS déjà porté ne change pas (il relie les tables du MDP) ; un ID
    /// manquant peut être ajouté. Le nom reste unique dans la base.
    /// </summary>
    [RelayCommand]
    private async Task EditBaseIdentityAsync(BenchmarkItem item)
    {
        if (_engine is null || IsBenchmarkLoading || !HasBenchmarkFolder) return;
        var initial = new MdpProject();
        FillFromBase(initial, item.Project);
        var hrs = await _shell.AskIdentityAsync(initial, IdentityLists, IdentityMode.EditBase, "Enregistrer dans le MDP");
        if (hrs is null) return;
        if (initial.Id.Length > 0) hrs.Id = initial.Id;
        hrs.Id = BenchmarkBase.NormalizeId(hrs.Id);
        if (BenchmarkBase.NameTaken(_benchmarkData, hrs.Name, item.Project) is { } homonym)
        {
            _shell.Notify($"Identité non enregistrée : le nom « {hrs.Name} » est déjà celui de {homonym.File}. Choisissez un autre nom.", isError: true);
            return;
        }
        if (initial.Id.Length == 0 && hrs.Id.Length > 0
            && _benchmarkData?.Projects.FirstOrDefault(p => p.IdHrs == hrs.Id && p.File != item.Project.File) is { } twin)
        {
            _shell.Notify($"Identité non enregistrée : l'ID {hrs.Id} est déjà celui de « {twin.Name} » ({twin.File}).", isError: true);
            return;
        }
        var path = Path.Combine(BenchmarkFolder, item.Project.File);
        IsBenchmarkLoading = true;
        BenchmarkActivity = $"Écriture de l'identité dans {item.Project.File}…";
        EngineRun r;
        try
        {
            r = await _engine.WriteMdpIdentityAsync(path, ProjectIdentity.WriteEngineFile(hrs, IdentityFile), CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _shell.Notify(ex.Message, isError: true);
            return;
        }
        finally
        {
            IsBenchmarkLoading = false;
            BenchmarkActivity = null;
        }
        if (!r.Succeeded)
        {
            _shell.Notify(r.ErrorMessage ?? "Identité non écrite.", isError: true);
            return;
        }
        // ID ajouté : la clé du MDP devient cet ID, sa maquette et ses données SIG suivent
        if (initial.Id.Length == 0 && hrs.Id.Length > 0) RenameKeyFiles(BenchmarkFolder, item.Project.Id, BenchmarkBase.Key(hrs.Id, item.Project.File));
        _shell.Notify($"Identité de « {hrs.Name} » enregistrée dans {item.Project.File}.");
        if (hrs.Adresse.Length > 0) _addressWanted = true;
        await RefreshBenchmarkAsync();
    }
}
