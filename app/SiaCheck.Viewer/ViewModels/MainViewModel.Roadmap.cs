using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SiaCheck.Viewer.Models;
using SiaCheck.Viewer.Services;

namespace SiaCheck.Viewer.ViewModels;

/// <summary>
/// Module Roadmap (docs/V8_PLAN.md, partie 3) : les projets repérés sur le serveur, leur état roadmap calculé par le
/// moteur (sia-check --roadmap) et leur suivi partagé par l'équipe (à traiter, en cours par XX, traité, écarté).
/// </summary>
public sealed partial class MainViewModel
{
    public const string RoadmapAll = "";
    public const string RoadmapMine = "@moi";

    private RoadmapStore? _roadmap;
    private readonly RoadmapMember _me = RoadmapStore.CurrentUser();
    private DispatcherTimer? _roadmapTimer;
    private CancellationTokenSource? _roadmapCts;
    private ICollectionView? _roadmapView;
    /// <summary>Projet ouvert depuis la roadmap : le retour à l'accueil ramène à la roadmap.</summary>
    private bool _returnToRoadmap;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsHome))] private bool _isRoadmap;
    public ObservableCollection<RoadmapItem> RoadmapItems { get; } = [];
    public ICollectionView RoadmapView => _roadmapView ??= CreateRoadmapView();
    public ObservableCollection<RoadmapMember> RoadmapTeam { get; } = [];

    [ObservableProperty] private string _roadmapSearch = "";
    [ObservableProperty] private string _roadmapCategory = RoadmapAll;
    [ObservableProperty] private string _roadmapSuivi = RoadmapAll;
    [ObservableProperty] private string _roadmapOrigin = RoadmapAll;
    [ObservableProperty] private string _roadmapPerson = RoadmapAll;
    public ObservableCollection<RoadmapFilterOption> RoadmapCategoryOptions { get; } = [];
    public ObservableCollection<RoadmapFilterOption> RoadmapStatusOptions { get; } = [];
    public ObservableCollection<RoadmapFilterOption> RoadmapOriginOptions { get; } = [];
    public ObservableCollection<RoadmapFilterOption> RoadmapPersonOptions { get; } = [];

    [ObservableProperty] private string _roadmapTitle = "Roadmap d'intégration";
    [ObservableProperty] private string _roadmapSummary = "";
    [ObservableProperty] private string? _roadmapError;
    [ObservableProperty] private string _roadmapShown = "";
    /// <summary>Avancement : traités sur les projets traitables (hors Minimum non atteint et écartés).</summary>
    [ObservableProperty] private int _roadmapDoneCount;
    [ObservableProperty] private int _roadmapTreatableCount;
    [ObservableProperty] private string _roadmapProgressText = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsRoadmapIdle))] private bool _isRoadmapUpdating;
    [ObservableProperty] private string? _roadmapActivity;
    public bool IsRoadmapIdle => !IsRoadmapUpdating;
    public string RoadmapFolderTooltip => RoadmapFolderPath is { } f ? $"Changer le dossier de la roadmap\n{f}" : "Choisir le dossier de la roadmap";
    public string RoadmapUser => $"Connecté : {_me.Nom}";

    /// <summary>Dossier de la roadmap : choisi, sinon déduit du dossier de la base (SIA CHECKER\Roadmap).</summary>
    private string? RoadmapFolderPath =>
        _settings.RoadmapFolder is { Length: > 0 } f && Directory.Exists(f) ? f : RoadmapStore.Locate(_settings.BenchmarkFolder);

    partial void OnRoadmapSearchChanged(string value) => RefreshRoadmapView();
    partial void OnRoadmapCategoryChanged(string value) => RefreshRoadmapView();
    partial void OnRoadmapSuiviChanged(string value) => RefreshRoadmapView();
    partial void OnRoadmapOriginChanged(string value) => RefreshRoadmapView();
    partial void OnRoadmapPersonChanged(string value) => RefreshRoadmapView();

    partial void OnIsRoadmapChanged(bool value)
    {
        if (value)
        {
            _roadmapTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => ReloadRoadmap(), Dispatcher.CurrentDispatcher);
            _roadmapTimer.Start();
        }
        else _roadmapTimer?.Stop();
    }

    private ICollectionView CreateRoadmapView()
    {
        var view = CollectionViewSource.GetDefaultView(RoadmapItems);
        view.Filter = o => o is RoadmapItem i && RoadmapMatches(i);
        // groupes par état roadmap, dans l'ordre de l'inventaire (Treegram, BIM OK, Plan, Minimum non atteint)
        view.GroupDescriptions.Add(new PropertyGroupDescription($"{nameof(RoadmapItem.Project)}.{nameof(RoadmapProject.Categorie)}"));
        return view;
    }

    internal bool RoadmapMatches(RoadmapItem i) =>
        i.Matches(RoadmapSearch.Trim())
        && (RoadmapCategory == RoadmapAll || i.Category == RoadmapCategory)
        && (RoadmapSuivi == RoadmapAll || i.Status.ToString() == RoadmapSuivi)
        && (RoadmapOrigin == RoadmapAll || i.Origin == RoadmapOrigin)
        && (RoadmapPerson == RoadmapAll
            || (RoadmapPerson == RoadmapMine ? i.IsMine
                : string.Equals(i.Track.PrisPar ?? i.Track.AssigneA, RoadmapPerson, StringComparison.OrdinalIgnoreCase)));

    private void RefreshRoadmapView()
    {
        RoadmapView.Refresh();
        var shown = RoadmapItems.Count(RoadmapMatches);
        RoadmapShown = shown == RoadmapItems.Count ? $"{shown} projets" : $"{shown} projets sur {RoadmapItems.Count}";
    }

    // ------------------------------------------------------------------ ouverture et lecture

    [RelayCommand]
    private void OpenRoadmap()
    {
        HomeError = null;
        if (RoadmapFolderPath is null)
        {
            var picked = _shell.PickFolder("Dossier de la roadmap (SIA CHECKER\\Roadmap, avec inventaire.json)", _settings.BenchmarkFolder);
            if (picked is null) return;
            _settings.RoadmapFolder = picked;
            _settings.Save(_paths);
        }
        IsRoadmap = true;
        ReloadRoadmap();
        FillRecents();                          // changements faits ailleurs (un collègue, un autre poste)
    }

    [RelayCommand]
    private void CloseRoadmap()
    {
        _returnToRoadmap = false;
        IsRoadmap = false;
        FillRecents();                          // pris, libérés, repris dans la roadmap : l'accueil suit
    }

    [RelayCommand]
    private void ChooseRoadmapFolder()
    {
        var picked = _shell.PickFolder("Dossier de la roadmap (SIA CHECKER\\Roadmap, avec inventaire.json)", RoadmapFolderPath ?? _settings.BenchmarkFolder);
        if (picked is null) return;
        _settings.RoadmapFolder = picked;
        _settings.Save(_paths);
        OnPropertyChanged(nameof(RoadmapFolderTooltip));
        ReloadRoadmap();
    }

    [RelayCommand]
    private void RefreshRoadmap() => ReloadRoadmap();

    /// <summary>Relit l'inventaire, le suivi de chaque projet et l'équipe ; les filtres sont gardés.</summary>
    internal void ReloadRoadmap()
    {
        RoadmapError = null;
        if (RoadmapFolderPath is not { } folder)
        {
            RoadmapItems.Clear();
            RoadmapError = "Dossier de la roadmap introuvable : choisissez SIA CHECKER\\Roadmap (bouton dossier, en haut à droite).";
            return;
        }
        _roadmap = new RoadmapStore(folder);
        OnPropertyChanged(nameof(RoadmapFolderTooltip));
        RoadmapInventory? inventory;
        try
        {
            inventory = _roadmap.LoadInventory();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            RoadmapError = $"Inventaire illisible ({ex.Message}) : relancez « Mettre à jour l'inventaire ».";
            return;
        }
        if (inventory is null)
        {
            RoadmapItems.Clear();
            RoadmapError = $"Pas encore d'inventaire dans {folder} : lancez « Mettre à jour l'inventaire » (lecture du serveur, en lecture seule).";
            UpdateRoadmapCounters(null);
            return;
        }
        _roadmap.Register(_me);
        var team = _roadmap.LoadTeam();
        if (!team.Any(m => string.Equals(m.Id, _me.Id, StringComparison.OrdinalIgnoreCase))) team.Add(_me);
        RoadmapTeam.Clear();
        foreach (var m in team) RoadmapTeam.Add(m);
        var names = team.ToDictionary(m => m.Id, m => m.Nom, StringComparer.OrdinalIgnoreCase);
        var tracks = _roadmap.LoadTracks(inventory.Projets.Select(p => p.Cle));
        RoadmapItems.Clear();
        foreach (var p in inventory.Projets)
        {
            var t = tracks.GetValueOrDefault(p.Cle);
            var track = t?.Track ?? new RoadmapTrack();
            RoadmapItems.Add(new RoadmapItem(p, track, t?.Conflict ?? false, _me.Id, names, team, _roadmap.ResolveProjectPath(track.Projet)));
        }
        RoadmapTitle = string.IsNullOrWhiteSpace(inventory.Titre) ? "Roadmap d'intégration" : inventory.Titre;
        RoadmapSummary = $"Inventaire du {inventory.Etabli} · {inventory.Projets.Count} projets";
        FillRoadmapFilters();
        UpdateRoadmapCounters(inventory);
        RefreshRoadmapView();
    }

    private void FillRoadmapFilters()
    {
        static void Fill(ObservableCollection<RoadmapFilterOption> target, IEnumerable<RoadmapFilterOption> options)
        {
            var list = options.ToList();
            if (target.Select(o => o.Label).SequenceEqual(list.Select(o => o.Label))) return;   // pas de clignotement des listes
            target.Clear();
            foreach (var o in list) target.Add(o);
        }
        int Count(Func<RoadmapItem, bool> f) => RoadmapItems.Count(f);
        Fill(RoadmapCategoryOptions, new[] { new RoadmapFilterOption(RoadmapAll, "Toutes les catégories") }
            .Concat(new[] { "Treegram", "BIM OK", "Plan", "Minimum" }.Select(c => new RoadmapFilterOption(c, $"{c} ({Count(i => i.Category == c)})"))));
        Fill(RoadmapStatusOptions, new[] { new RoadmapFilterOption(RoadmapAll, "Tous les suivis") }
            .Concat(new[] { (RoadmapStatus.ToDo, "À traiter"), (RoadmapStatus.InProgress, "En cours"), (RoadmapStatus.Done, "Traités"), (RoadmapStatus.Discarded, "Écartés") }
                .Select(s => new RoadmapFilterOption(s.Item1.ToString(), $"{s.Item2} ({Count(i => i.Status == s.Item1)})"))));
        Fill(RoadmapOriginOptions, new[] { new RoadmapFilterOption(RoadmapAll, "Toutes les origines") }
            .Concat(RoadmapItems.GroupBy(i => i.Origin).OrderBy(g => g.Key).Select(g => new RoadmapFilterOption(g.Key, $"{g.Key} ({g.Count()})"))));
        Fill(RoadmapPersonOptions, new[] { new RoadmapFilterOption(RoadmapAll, "Toute l'équipe"), new RoadmapFilterOption(RoadmapMine, "Mes projets") }
            .Concat(RoadmapTeam.Where(m => !string.Equals(m.Id, _me.Id, StringComparison.OrdinalIgnoreCase)).Select(m => new RoadmapFilterOption(m.Id, m.Nom))));
    }

    private void UpdateRoadmapCounters(RoadmapInventory? inventory)
    {
        var treatable = RoadmapItems.Where(i => i.Category != "Minimum" && !i.IsDiscarded).ToList();
        RoadmapTreatableCount = treatable.Count;
        RoadmapDoneCount = treatable.Count(i => i.IsDone);
        var inProgress = RoadmapItems.Count(i => i.IsInProgress);
        RoadmapProgressText = inventory is null ? ""
            : $"{RoadmapDoneCount} traités sur {RoadmapTreatableCount} projets traitables · {inProgress} en cours · " +
              $"{RoadmapItems.Count(i => i.IsDiscarded)} écartés";
    }

    // ------------------------------------------------------------------ suivi

    /// <summary>Écrit le suivi d'un projet (relu juste avant) puis relit la liste ; false si refusé.</summary>
    private bool WriteRoadmap(RoadmapItem item, Func<RoadmapTrack, string?> change, string note = "")
    {
        if (_roadmap is null) return false;
        var w = _roadmap.Update(item.Key, item.Track.Revision, _me.Id, change, note);
        if (!w.Ok) _shell.Notify($"« {item.Name} » : {w.Refused}", isError: true);
        ReloadRoadmap();
        if (w.Ok) FillRecents();                // l'accueil suit tout de suite (projet pris, libéré, repris)
        return w.Ok;
    }

    private RoadmapItem? Current(RoadmapItem item) => RoadmapItems.FirstOrDefault(i => i.Key == item.Key) ?? item;

    /// <summary>
    /// Démarrer : le projet passe « en cours, par moi ». Projet déjà créé : il s'ouvre. IFC exploitable : la fiche projet
    /// s'ouvre, préremplie, et le projet est généré depuis l'IFC du serveur (lu sans modification). Sinon, le dossier
    /// utile s'ouvre (affaire Easy-KUTCH à exporter, dossier du projet sur le serveur).
    /// </summary>
    [RelayCommand]
    private async Task StartRoadmapAsync(RoadmapItem? item)
    {
        if (item is null) return;
        if (item.IsTakenByOther)
        {
            _shell.Notify($"« {item.Name} » : {item.StartTooltip.ToLowerInvariant()}.", isError: true);
            return;
        }
        if (item.CreatedProject is { } dir)
        {
            if (!item.IsInProgress && !item.IsDone
                && !WriteRoadmap(item, t => RoadmapRules.Take(t, _me.Id), item.IsStarted ? "repris là où il en était" : "")) return;
            await OpenFromRoadmapAsync(dir);
            return;
        }
        if (item.CanGenerate)
        {
            await CreateRoadmapProjectAsync(item);
            return;
        }
        if (!WriteRoadmap(item, t => RoadmapRules.Take(t, _me.Id))) return;
        if (item.Project.Easykutch is { } ek) OpenServerPath(Path.GetDirectoryName(ek.Chemin)!, item);
        else if (item.HasServerFolder) OpenServerPath(item.Project.Chemin, item);
    }

    /// <summary>
    /// Fiche projet préremplie (identité tirée de l'inventaire, IFC retenu, dossier Roadmap\Projets) : maquette IFC
    /// (génération V4) ou dossier Treegram. Le nom du projet doit être unique : la fiche refuse un dossier qui existe.
    /// </summary>
    [RelayCommand]
    private async Task CreateRoadmapProjectAsync(RoadmapItem? item)
    {
        if (item is null || _roadmap is null) return;
        if (item.IsTakenByOther)
        {
            _shell.Notify($"« {item.Name} » est en traitement par quelqu'un d'autre.", isError: true);
            return;
        }
        var treegram = item.Category == "Treegram" && !item.CanGenerate;
        var initial = new ProjectSheet("", item.Identity(IdentityLists))
        {
            Ifc = treegram ? null : item.Project.IfcRetenu?.Chemin ?? "",
            OutDir = _roadmap.ProjectsDir,
        };
        var sheet = await _shell.AskProjectSheetAsync(initial, IdentityLists, creating: true, s => CheckSheet(s, null));
        if (sheet is null || Refused(CheckSheet(sheet, null))) return;
        var current = Current(item)!;
        if (sheet.IsIfc)
        {
            var outDir = sheet.OutDir ?? _roadmap.ProjectsDir;
            var dir = Path.Combine(outDir, CleanName(sheet.Identity.Name.Length > 0 ? sheet.Identity.Name : Path.GetFileNameWithoutExtension(sheet.Ifc!)));
            if (!WriteRoadmap(current, t => RoadmapRules.Take(t, _me.Id) ?? SetProject(t, dir), "projet créé depuis l'IFC")) return;
            Directory.CreateDirectory(outDir);
            _returnToRoadmap = true;
            IsRoadmap = false;
            await CreateFromIfcAsync(sheet);
            if (Document is null && !IsAnalysing)            // génération impossible : retour à la roadmap, avec la raison
            {
                var why = HomeError ?? AnalysisError;
                BackToRoadmap();
                RoadmapError = why;
            }
            return;
        }
        var folderName = Path.GetFileName(ProjectFolder.Normalize(sheet.Folder));
        if (sheet.Identity.Name.Length == 0) sheet.Identity.Name = folderName;
        if (!WriteRoadmap(current, t => RoadmapRules.Take(t, _me.Id) ?? SetProject(t, sheet.Folder), "projet Treegram rattaché")) return;
        _settings.SetMdpProject(sheet.Folder, sheet.Identity);
        _settings.AddIfMissing(sheet.Folder, folderName);
        _settings.Save(_paths);
        await OpenFromRoadmapAsync(sheet.Folder);
    }

    /// <summary>Note le projet créé, relatif à la roadmap s'il y est rangé : un collègue qui le reprend le retrouve.</summary>
    private string? SetProject(RoadmapTrack t, string dir)
    {
        var full = ProjectFolder.Normalize(dir);
        t.Projet = _roadmap?.StoredProjectPath(full) ?? full;
        return null;
    }

    private async Task OpenFromRoadmapAsync(string dir)
    {
        _returnToRoadmap = true;
        IsRoadmap = false;
        if (GenerationReport.Exists(dir)) await OpenGeneratedDirAsync(dir);
        else await OpenAsync(dir);
        if (Document is null && !IsAnalysing) BackToRoadmap();
    }

    /// <summary>Retour depuis un projet ouvert par la roadmap.</summary>
    private bool BackToRoadmap()
    {
        if (!_returnToRoadmap) return false;
        _returnToRoadmap = false;
        IsRoadmap = true;
        ReloadRoadmap();
        return true;
    }

    /// <summary>
    /// Libérer un projet en cours : il repasse « À traiter », rien n'est supprimé. Le projet déjà créé reste dans
    /// Roadmap\Projets et la note « où j'en suis » rejoint l'historique : soi-même plus tard, ou un collègue, le
    /// reprend là où il en est (« Reprendre »).
    /// </summary>
    [RelayCommand]
    private async Task ReleaseRoadmapAsync(RoadmapItem? item)
    {
        if (item is null || !item.IsInProgress) return;
        var kept = item.CreatedProject is { } dir
            ? $"Le projet déjà créé est gardé tel quel ({Path.GetFileName(dir)}, dans Roadmap\\Projets) : celui qui le reprend repart de là."
            : "Rien n'est supprimé.";
        var other = item.IsTakenByOther ? $"\n\nAttention : il est en traitement par {item.TakenBy}." : "";
        var answer = await _shell.AskAsync("Libérer le projet",
            $"« {item.Name} » repasse « À traiter » : vous pourrez le reprendre plus tard, ou quelqu'un d'autre prendra le relais.\n\n{kept}{other}",
            [("Où en êtes-vous ? (facultatif, visible par l'équipe dans l'historique)", "")], "Libérer");
        if (answer is null) return;
        // la note garde aussi l'avancement au moment de la libération (espaces tranchés), pour qui reprendra
        var parts = new[] { "libéré", item.CreatedProject is { } d ? RoadmapItem.WorkProgress(d) : null, answer[0].Trim() };
        if (!WriteRoadmap(item, t => RoadmapRules.Release(t, _me.Id), string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p))))) return;
        // le projet quitte l'accueil (rien n'est supprimé : « Reprendre » le ramène) ; un dossier Treegram sort des récents
        if (item.CreatedProject is { } created && _settings.Recents.RemoveAll(r => ProjectFolder.Same(r.Path, created)) > 0)
        {
            _settings.Save(_paths);
            FillRecents();
        }
        _shell.Notify($"« {item.Name} » libéré : il est « À traiter » dans la roadmap, le travail fait est gardé.");
    }

    /// <summary>
    /// Libérer depuis l'accueil (clic droit sur un projet créé depuis la roadmap) : même chose que depuis la roadmap.
    /// </summary>
    [RelayCommand]
    private async Task ReleaseFromHomeAsync(RecentItem? recent)
    {
        if (recent is null) return;
        ReloadRoadmap();
        var item = RoadmapItems.FirstOrDefault(i => i.CreatedProject is { } d && ProjectFolder.Same(d, recent.Project.Path));
        if (item is null)
            _shell.Notify($"« {recent.DisplayName} » n'est lié à aucun projet de la roadmap.", isError: true);
        else if (!item.IsInProgress)
            _shell.Notify($"« {recent.DisplayName} » n'est pas en cours dans la roadmap (statut : {item.StatusLabel.ToLowerInvariant()}).");
        else await ReleaseRoadmapAsync(item);
    }

    /// <summary>Rouvrir un projet traité ou écarté : retour à « À traiter ».</summary>
    [RelayCommand]
    private void ReopenRoadmap(RoadmapItem? item)
    {
        if (item is not null && item.CanReopen) WriteRoadmap(item, t => RoadmapRules.Release(t, _me.Id), "rouvert");
    }

    /// <summary>Où en est le projet : statut, projet créé, et tout l'historique du suivi avec les notes.</summary>
    [RelayCommand]
    private async Task ShowRoadmapHistoryAsync(RoadmapItem? item)
    {
        if (item is not null) await _shell.ShowMessageAsync($"Historique · {item.Name}", item.HistoryReport);
    }

    [RelayCommand]
    private async Task DoneRoadmapAsync(RoadmapItem? item)
    {
        if (item is null) return;
        if (!await _shell.ConfirmAsync("Marquer traité",
                $"« {item.Name} » passe à « Traité ».\n\nUn projet créé depuis la roadmap passe aussi « Traité » tout seul quand il est ajouté à la base.",
                "Marquer traité", "Annuler")) return;
        WriteRoadmap(item, t => RoadmapRules.Done(t, _me.Id), "marqué traité");
    }

    [RelayCommand]
    private async Task DiscardRoadmapAsync(RoadmapItem? item)
    {
        if (item is null) return;
        var answer = await _shell.AskAsync("Écarter le projet",
            $"« {item.Name} » ne sera pas traité. Pourquoi ? (maquette inexploitable, hors périmètre, doublon…)",
            [("Raison", item.Track.Raison ?? "")], "Écarter");
        if (answer is null) return;
        WriteRoadmap(item, t => RoadmapRules.Discard(t, _me.Id, answer[0]), answer[0].Trim());
    }

    [RelayCommand]
    private void AssignRoadmap(RoadmapAssignChoice? choice)
    {
        if (choice is null || choice.IsCurrent) return;
        WriteRoadmap(choice.Item, t => RoadmapRules.Assign(t, choice.Login), choice.Login is null ? "assignation retirée" : $"assigné à {choice.Name}");
    }

    [RelayCommand]
    private void OpenRoadmapServerFolder(RoadmapItem? item)
    {
        if (item?.HasServerFolder == true) OpenServerPath(item.Project.Chemin, item);
    }

    [RelayCommand]
    private void OpenRoadmapEasyKutch(RoadmapItem? item)
    {
        if (item?.Project.Easykutch is { } ek) OpenServerPath(Path.GetDirectoryName(ek.Chemin)!, item);
    }

    [RelayCommand]
    private void OpenRoadmapTable()
    {
        if (_roadmap is null) return;
        var name = _roadmap.LoadInventory()?.Tableau is { Length: > 0 } t ? t : "Tableau roadmap CALC.xlsx";
        var file = Path.Combine(_roadmap.Folder, name);
        if (File.Exists(file)) _shell.OpenFile(file);
        else _shell.Notify($"Tableau introuvable : {file}", isError: true);
    }

    [RelayCommand]
    private void OpenRoadmapDirectory()
    {
        if (_roadmap is not null && Directory.Exists(_roadmap.Folder)) _shell.OpenFile(_roadmap.Folder);
    }

    /// <summary>Ouvre un dossier du serveur (lecteur, sinon chemin réseau) dans l'Explorateur : rien n'y est écrit.</summary>
    private void OpenServerPath(string path, RoadmapItem item)
    {
        var network = item.Project.Lien.Length > 0 && path.StartsWith(item.Project.Chemin, StringComparison.OrdinalIgnoreCase)
            ? item.Project.Lien + path[item.Project.Chemin.Length..] : null;
        var target = Directory.Exists(path) ? path : network is not null && Directory.Exists(network) ? network : null;
        if (target is null)
        {
            _shell.Notify($"Dossier inaccessible : {path}. Le lecteur du serveur est-il connecté ?", isError: true);
            return;
        }
        _shell.OpenFile(target);
    }

    /// <summary>Projet ajouté à la base : le projet de la roadmap qui l'a créé passe « Traité ».</summary>
    internal void MarkRoadmapDone(string projectDir)
    {
        var folder = RoadmapFolderPath;
        if (folder is null) return;
        var store = new RoadmapStore(folder);
        try
        {
            if (store.LoadInventory() is not { } inventory) return;
            foreach (var (key, state) in store.LoadTracks(inventory.Projets.Select(p => p.Cle)))
                if (store.ResolveProjectPath(state.Track.Projet) is { } p && ProjectFolder.Same(p, projectDir) && state.Track.Etat != RoadmapStatus.Done)
                    store.Update(key, state.Track.Revision, _me.Id, t => RoadmapRules.Done(t, _me.Id), "ajouté à la base");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // la roadmap reste à jour à la main (Marquer traité)
        }
    }

    // ------------------------------------------------------------------ mise à jour de l'inventaire

    /// <summary>
    /// Lance la commande du moteur (sia-check --roadmap) : « cache » recalcule depuis les lectures déjà faites (quelques
    /// secondes) ; sinon le serveur est relu en lecture seule (long la première fois, ensuite seules les nouveautés).
    /// </summary>
    [RelayCommand]
    private async Task UpdateRoadmapInventoryAsync(string? mode)
    {
        if (_engine is null || _roadmap is null || IsRoadmapUpdating) return;
        if (!File.Exists(_roadmap.SettingsFile))
        {
            _shell.Notify($"Réglages introuvables : {_roadmap.SettingsFile} (racines du serveur et décisions).", isError: true);
            return;
        }
        var fromCache = mode == "cache";
        if (!fromCache && !await _shell.ConfirmAsync("Mettre à jour l'inventaire",
                "Le serveur est relu, en lecture seule : listage des dossiers, lecture des IFC et des plans PDF. La première fois, " +
                "cela peut prendre plusieurs heures ; ensuite, seules les nouveautés sont lues.\n\nLe suivi des projets n'est pas touché.",
                "Lancer", "Annuler")) return;
        IsRoadmapUpdating = true;
        RoadmapActivity = fromCache ? "Recalcul depuis les lectures déjà faites…" : "Lecture du serveur…";
        _roadmapCts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<AnalysisProgress>(p => RoadmapActivity = p.Label);
            var r = await _engine.RoadmapAsync(_roadmap.SettingsFile, fromCache, progress, _roadmapCts.Token);
            if (!r.Succeeded)
                _shell.Notify("Inventaire non mis à jour : " + (r.ErrorMessage ?? $"le moteur s'est arrêté avec le code {r.ExitCode}."), isError: true);
            else _shell.Notify("Inventaire mis à jour.");
        }
        catch (OperationCanceledException)
        {
            _shell.Notify("Mise à jour de l'inventaire arrêtée : elle reprendra là où elle s'est arrêtée.");
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _shell.Notify("Inventaire non mis à jour : " + ex.Message, isError: true);
        }
        finally
        {
            IsRoadmapUpdating = false;
            RoadmapActivity = null;
            _roadmapCts = null;
        }
        ReloadRoadmap();
    }

    [RelayCommand]
    private void CancelRoadmapUpdate() => _roadmapCts?.Cancel();
}
