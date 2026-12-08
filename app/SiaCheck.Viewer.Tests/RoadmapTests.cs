using System.IO;
using SiaCheck.Viewer.Services;
using SiaCheck.Viewer.ViewModels;

namespace SiaCheck.Viewer.Tests;

/// <summary>Module Roadmap (docs/V8_PLAN.md, parties 2 à 4) : inventaire du moteur, suivi partagé, actions.</summary>
public class RoadmapTests
{
    /// <summary>Inventaire au format écrit par le moteur (classement.ecrire_inventaire).</summary>
    private static string Inventory(string ifc) => $$"""
        {"version": 1, "titre": "Projets du scan", "etabli": "07.12.2026 09:33", "tableau": "Tableau roadmap.xlsx",
         "compteurs": {"Projet Treegram": 1, "Projet BIM OK": 2, "Projet Plan": 1, "Minimum non atteint": 1},
         "projets": [
          {"cle": "2020-vd-lausanne-alpha", "nom": "Lausanne · Alpha (VD, 2020)", "origine": "Offres A",
           "chemin": "X:\\srv\\Alpha", "lien": "", "etat": "Projet BIM OK", "categorie": "Projet BIM OK", "ifc": "Oui",
           "plans": "Oui", "infos": "Partiel", "remarques": "IFC retenu", "notes": "", "dossier": "2020_VD_Lausanne_Alpha",
           "canton": "VD", "annee": "2020", "code": "1746.00", "treegram": "",
           "ifc_retenu": {"fichier": "Alpha_ARC.ifc", "chemin": {{System.Text.Json.JsonSerializer.Serialize(ifc)}},
                          "logiciel": "ArchiCAD", "detail": "12 pièces", "exploitable": true},
           "easykutch": null, "maquette_native": null},
          {"cle": "2021-ge-geneve-beta", "nom": "Genève · Beta (GE, 2021)", "origine": "Offres A", "chemin": "X:\\srv\\Beta",
           "lien": "", "etat": "Projet BIM OK (IFC ATTIC à exporter)", "categorie": "Projet BIM OK", "ifc": "IFC ATTIC à exporter",
           "plans": "Non", "infos": "Non", "remarques": "", "notes": "", "dossier": "2021_GE_Genève_Beta", "canton": "GE",
           "annee": "2021", "code": "", "treegram": "", "ifc_retenu": null,
           "easykutch": {"chemin": "X:\\srv\\Beta\\EK\\a.wdz", "mo": 3.2, "date": "01.02.2021"}, "maquette_native": null},
          {"cle": "2019-fr-bulle-gamma", "nom": "Bulle · Gamma (FR, 2019)", "origine": "B9 - DEV", "chemin": "X:\\srv\\Gamma",
           "lien": "", "etat": "Projet Plan", "categorie": "Projet Plan", "ifc": "Non", "plans": "Oui", "infos": "Non",
           "remarques": "", "notes": "", "dossier": "2019_FR_Bulle_Gamma", "canton": "FR", "annee": "2019", "code": "",
           "treegram": "", "ifc_retenu": null, "easykutch": null, "maquette_native": null},
          {"cle": "2018-vs-sion-zeta", "nom": "Sion · Zeta (VS, 2018)", "origine": "Offres A", "chemin": "X:\\srv\\Zeta",
           "lien": "", "etat": "Minimum non atteint", "categorie": "Minimum non atteint", "ifc": "Non", "plans": "Non",
           "infos": "Non", "remarques": "Ni IFC exploitable", "notes": "", "dossier": "2018_VS_Sion_Zeta", "canton": "VS",
           "annee": "2018", "code": "", "treegram": "", "ifc_retenu": null, "easykutch": null, "maquette_native": null},
          {"cle": "treegram-introuvable", "nom": "Introuvable", "origine": "", "chemin": "", "lien": "", "etat": "Projet Treegram",
           "categorie": "Projet Treegram", "ifc": "—", "plans": "—", "infos": "—", "remarques": "nom à préciser", "notes": "",
           "dossier": "", "canton": "", "annee": "", "code": "", "treegram": "Introuvable", "ifc_retenu": null,
           "easykutch": null, "maquette_native": null}]}
        """;

    private static (TempDir Tmp, string Roadmap, string Base, string Ifc) Folders()
    {
        var tmp = new TempDir();
        var root = Path.Combine(tmp.Path, "SIA CHECKER");
        var roadmap = Directory.CreateDirectory(Path.Combine(root, "Roadmap")).FullName;
        var baseDir = Directory.CreateDirectory(Path.Combine(root, "Base")).FullName;
        var ifc = Path.Combine(tmp.Path, "srv", "Alpha_ARC.ifc");
        Directory.CreateDirectory(Path.GetDirectoryName(ifc)!);
        File.WriteAllText(ifc, "ISO-10303-21;");
        File.WriteAllText(Path.Combine(roadmap, "inventaire.json"), Inventory(ifc));
        return (tmp, roadmap, baseDir, ifc);
    }

    private static MainViewModel Open(TempDir tmp, string baseDir, FakeShell shell)
    {
        var vm = new MainViewModel(shell, new AppPaths(tmp.Path, tmp.Path), new AppSettings { BenchmarkFolder = baseDir }, enginePath: null);
        vm.OpenRoadmapCommand.Execute(null);
        return vm;
    }

    [Fact]
    public void Roadmap_folder_is_deduced_from_the_base_and_from_the_dev_base()
    {
        var (tmp, roadmap, baseDir, _) = Folders();
        using var _t = tmp;
        Assert.Equal(roadmap, RoadmapStore.Locate(baseDir));
        var dev = Directory.CreateDirectory(Path.Combine(tmp.Path, "SIA CHECKER", "DEV", "Base")).FullName;
        Assert.Equal(roadmap, RoadmapStore.Locate(dev));
        Assert.Null(RoadmapStore.Locate(Path.Combine(tmp.Path, "ailleurs")));
    }

    [Fact]
    public void Reads_the_engine_inventory()
    {
        var (tmp, roadmap, _, ifc) = Folders();
        using var _t = tmp;
        var inv = new RoadmapStore(roadmap).LoadInventory()!;
        Assert.Equal(5, inv.Projets.Count);
        Assert.Equal(2, inv.Compteurs["Projet BIM OK"]);
        var alpha = inv.Projets[0];
        Assert.Equal(ifc, alpha.IfcRetenu!.Chemin);
        Assert.True(alpha.IfcRetenu.Exploitable);
        Assert.Equal(3.2, inv.Projets[1].Easykutch!.Mo);
        var item = new RoadmapItem(alpha, new RoadmapTrack(), false, "moi", new Dictionary<string, string>(), []);
        Assert.Equal("BIM OK", item.Category);
        Assert.Equal("", item.CategoryDetail);
        var beta = new RoadmapItem(inv.Projets[1], new RoadmapTrack(), false, "moi", new Dictionary<string, string>(), []);
        Assert.Equal("IFC ATTIC à exporter", beta.CategoryDetail);
        var identity = item.Identity();
        Assert.Equal(("Alpha", "Lausanne", "VD", "1746.00"), (identity.Name, identity.Commune, identity.Canton, identity.Id));
    }

    [Fact]
    public void The_identity_card_found_by_the_scan_prefills_the_project_sheet()
    {
        var project = new RoadmapProject
        {
            Nom = "Quartier · Tour Alpha (VD, 2022)", Canton = "VD", Code = "1234.00",
            Identite = new RoadmapIdentity
            {
                Nom = "Tour Alpha", Commune = "Lausanne", Canton = "VD", Adresse = "Chemin des Essais, 1000 Lausanne",
                Terrain = "4250", TypeBatiment = "Mixte", TypeProjet = "Construction / Assainissement",
                UniteRef = "Logements (221), Chambres hôtel (160)", Affectation = "Autres", Logements = "221",
            },
        };
        var item = new RoadmapItem(project, new RoadmapTrack(), false, "moi", new Dictionary<string, string>(), []);
        var id = item.Identity();
        Assert.Equal(("1234.00", "Tour Alpha", "Lausanne", "VD"), (id.Id, id.Name, id.Commune, id.Canton));
        Assert.Equal(("Chemin des Essais, 1000 Lausanne", "4250"), (id.Adresse, id.Terrain));
        Assert.Equal("Logement Mixte (>10% autres affectations)", id.Typologie);
        Assert.Equal("", id.Intervention);                    // intitulé du modèle de fiche : pas un choix

        // sans carte d'identité (ancien inventaire) : le nom de la ligne, comme avant
        project.Identite = null!;
        id = item.Identity();
        Assert.Equal(("Tour Alpha", "Quartier", "", ""), (id.Name, id.Commune, id.Typologie, id.Adresse));
    }

    [Theory]
    [InlineData("Logements", "", "", "Logement (100-90% SU)")]
    [InlineData("Ecole primaire", "", "", "Ecole")]
    [InlineData("Hôtel", "", "", "Hôtel")]
    [InlineData("Bureaux", "", "", "Activités (Bureaux, Artisanat, Commerce)")]
    [InlineData("", "", "Logement, Commerce", "Logement Mixte (>10% autres affectations)")]
    [InlineData("", "", "Logement", "Logement (100-90% SU)")]
    [InlineData("Formation", "", "", "Ecole")]
    [InlineData("Administratif / Industriel", "", "", "Activités (Bureaux, Artisanat, Commerce)")]
    [InlineData("Industriel", "", "", "Industriel")]
    [InlineData("", "Villas (77)", "Autres", "Logement Mixte (>10% autres affectations)")]
    [InlineData("", "", "Autres", "")]
    [InlineData("Divers", "", "", "")]
    public void Typology_is_deduced_only_when_clear(string type, string unit, string use, string expected) =>
        Assert.Equal(expected, RoadmapIdentityRules.Typology(new RoadmapIdentity { TypeBatiment = type, UniteRef = unit, Affectation = use }));

    [Theory]
    [InlineData("Construction", "Nouvelle construction")]
    [InlineData("Rénovation", "Renovation")]
    [InlineData("Transformation et assainissement", "Renovation")]
    [InlineData("Construction / Assainissement", "")]
    [InlineData("", "")]
    public void Intervention_is_deduced_only_when_clear(string type, string expected) =>
        Assert.Equal(expected, RoadmapIdentityRules.Intervention(type));

    [Fact]
    public void Taking_a_project_already_taken_is_refused()
    {
        var (tmp, roadmap, _, _) = Folders();
        using var _t = tmp;
        var store = new RoadmapStore(roadmap);
        var seen = store.ReadTrack("2019-fr-bulle-gamma").Revision;
        Assert.True(store.Update("2019-fr-bulle-gamma", seen, "alice", t => RoadmapRules.Take(t, "alice")).Ok);
        // bob a lu la liste avant qu'alice prenne le projet : sa révision est périmée
        var late = store.Update("2019-fr-bulle-gamma", seen, "bob", t => RoadmapRules.Take(t, "bob"));
        Assert.False(late.Ok);
        Assert.Contains("alice", late.Refused);
        // relu à jour, c'est la règle qui refuse
        var fresh = store.Update("2019-fr-bulle-gamma", late.Track.Revision, "bob", t => RoadmapRules.Take(t, "bob"));
        Assert.Equal("en traitement par alice.", fresh.Refused);
        var track = store.ReadTrack("2019-fr-bulle-gamma");
        Assert.Equal((RoadmapStatus.InProgress, "alice", 1), (track.Etat, track.PrisPar, track.Revision));
        Assert.Single(track.Historique);
        Assert.Contains("\"etat\": \"en_cours\"", File.ReadAllText(store.TrackFile("2019-fr-bulle-gamma")));
    }

    [Fact]
    public void A_onedrive_conflict_copy_is_flagged_and_the_most_advanced_version_kept()
    {
        var (tmp, roadmap, _, _) = Folders();
        using var _t = tmp;
        var store = new RoadmapStore(roadmap);
        store.Update("2018-vs-sion-zeta", 0, "alice", t => RoadmapRules.Take(t, "alice"));
        var copy = Path.Combine(store.TrackDir, "2018-vs-sion-zeta-PC-BOB.json");
        File.WriteAllText(copy, """{"etat": "ecarte", "raison": "doublon", "revision": 3, "historique": []}""");
        var tracks = store.LoadTracks(["2018-vs-sion-zeta", "2019-fr-bulle-gamma"]);
        Assert.True(tracks["2018-vs-sion-zeta"].Conflict);
        Assert.Equal(RoadmapStatus.Discarded, tracks["2018-vs-sion-zeta"].Track.Etat);
        Assert.False(tracks.ContainsKey("2019-fr-bulle-gamma"));
    }

    [Fact]
    public void Page_lists_filters_and_counts_the_projects()
    {
        var (tmp, _, baseDir, _) = Folders();
        using var _t = tmp;
        var vm = Open(tmp, baseDir, new FakeShell());
        Assert.True(vm.IsRoadmap);
        Assert.False(vm.IsHome);
        Assert.Null(vm.RoadmapError);
        Assert.Equal(5, vm.RoadmapItems.Count);
        Assert.Equal(4, vm.RoadmapTreatableCount);                 // le Minimum non atteint ne compte pas
        vm.RoadmapCategory = "BIM OK";
        Assert.Equal(2, vm.RoadmapView.Cast<object>().Count());
        vm.RoadmapCategory = MainViewModel.RoadmapAll;
        vm.RoadmapSearch = "genève";
        Assert.Equal("Genève · Beta (GE, 2021)", vm.RoadmapView.Cast<RoadmapItem>().Single().Name);
        vm.RoadmapSearch = "";
        vm.RoadmapOrigin = "B9 - DEV";
        Assert.Single(vm.RoadmapView.Cast<object>());
        Assert.Contains(vm.RoadmapTeam, m => m.Id == RoadmapStore.CurrentUser().Id);   // inscrit dans l'équipe
        vm.CloseRoadmapCommand.Execute(null);
        Assert.True(vm.IsHome);
    }

    [Fact]
    public async Task Start_takes_the_project_and_offers_the_ifc_project_sheet()
    {
        var (tmp, roadmap, baseDir, ifc) = Folders();
        using var _t = tmp;
        var shell = new FakeShell { SheetAnswer = s => s };
        var vm = Open(tmp, baseDir, shell);
        var alpha = vm.RoadmapItems.Single(i => i.Key == "2020-vd-lausanne-alpha");
        Assert.True(alpha.CanGenerate);
        await vm.StartRoadmapCommand.ExecuteAsync(alpha);
        Assert.Equal(ifc, shell.SheetShown!.Ifc);
        Assert.Equal(Path.Combine(roadmap, "Projets"), shell.SheetShown.OutDir);
        Assert.Equal("Alpha", shell.SheetShown.Identity.Name);
        var track = new RoadmapStore(roadmap).ReadTrack("2020-vd-lausanne-alpha");
        Assert.Equal(RoadmapStatus.InProgress, track.Etat);
        Assert.Equal(RoadmapStore.CurrentUser().Id, track.PrisPar);
        Assert.Equal(Path.Combine("Projets", "Alpha"), track.Projet);   // relatif : un collègue le retrouve
    }

    [Fact]
    public async Task Discard_needs_a_reason_and_reopen_brings_it_back()
    {
        var (tmp, roadmap, baseDir, _) = Folders();
        using var _t = tmp;
        var shell = new FakeShell { AskAnswer = ["  "] };
        var vm = Open(tmp, baseDir, shell);
        var zeta = vm.RoadmapItems.Single(i => i.Key == "2018-vs-sion-zeta");
        await vm.DiscardRoadmapCommand.ExecuteAsync(zeta);
        Assert.Contains(shell.Notes, n => n.Contains("indiquez pourquoi"));
        shell.AskAnswer = ["plans scannés seulement"];
        await vm.DiscardRoadmapCommand.ExecuteAsync(vm.RoadmapItems.Single(i => i.Key == "2018-vs-sion-zeta"));
        zeta = vm.RoadmapItems.Single(i => i.Key == "2018-vs-sion-zeta");
        Assert.True(zeta.IsDiscarded);
        Assert.Equal("plans scannés seulement", zeta.StatusDetail);
        vm.ReopenRoadmapCommand.Execute(zeta);
        Assert.True(vm.RoadmapItems.Single(i => i.Key == "2018-vs-sion-zeta").IsToDo);
    }

    [Fact]
    public void Assign_and_mark_done_when_the_project_is_added_to_the_base()
    {
        var (tmp, roadmap, baseDir, _) = Folders();
        using var _t = tmp;
        var vm = Open(tmp, baseDir, new FakeShell());
        var gamma = vm.RoadmapItems.Single(i => i.Key == "2019-fr-bulle-gamma");
        var me = gamma.AssignChoices.Single(c => c.Login == RoadmapStore.CurrentUser().Id);
        vm.AssignRoadmapCommand.Execute(me);
        gamma = vm.RoadmapItems.Single(i => i.Key == "2019-fr-bulle-gamma");
        Assert.StartsWith("assigné à", gamma.StatusDetail);
        Assert.True(gamma.IsMine);

        // un projet créé depuis la roadmap, puis ajouté à la base : il passe « Traité »
        var store = new RoadmapStore(roadmap);
        var dir = Directory.CreateDirectory(Path.Combine(roadmap, "Projets", "Gamma")).FullName;
        store.Update("2019-fr-bulle-gamma", gamma.Track.Revision, "moi", t => { t.Projet = dir; return RoadmapRules.Take(t, "moi"); });
        vm.MarkRoadmapDone(dir + Path.DirectorySeparatorChar);
        Assert.Equal(RoadmapStatus.Done, store.ReadTrack("2019-fr-bulle-gamma").Etat);
        Assert.Equal("ajouté à la base", store.ReadTrack("2019-fr-bulle-gamma").Historique[^1].Note);
    }

    [Fact]
    public void Release_keeps_the_created_project_and_drops_only_my_assignment()
    {
        var t = new RoadmapTrack { AssigneA = "moi", Projet = @"Projets\Gamma" };
        RoadmapRules.Take(t, "moi");
        RoadmapRules.Release(t, "moi");
        Assert.Equal((RoadmapStatus.ToDo, null, null, @"Projets\Gamma"), (t.Etat, t.PrisPar, t.AssigneA, t.Projet));
        var other = new RoadmapTrack { AssigneA = "alice" };
        RoadmapRules.Take(other, "moi");
        RoadmapRules.Release(other, "moi");
        Assert.Equal("alice", other.AssigneA);                    // l'assignation d'un autre reste
    }

    [Fact]
    public void A_project_path_written_on_a_colleagues_computer_is_found_here()
    {
        var (tmp, roadmap, _, _) = Folders();
        using var _t = tmp;
        var store = new RoadmapStore(roadmap);
        var here = Directory.CreateDirectory(Path.Combine(roadmap, "Projets", "Alpha")).FullName;
        Assert.Equal(Path.Combine("Projets", "Alpha"), store.StoredProjectPath(here + Path.DirectorySeparatorChar));
        Assert.Equal(here, store.ResolveProjectPath(Path.Combine("Projets", "Alpha")));
        // ancien suivi : chemin absolu du dossier synchronisé d'un collègue
        Assert.Equal(here, store.ResolveProjectPath(@"C:\Users\alice\HRS\SIA CHECKER\Roadmap\Projets\Alpha"));
        Assert.Null(store.ResolveProjectPath(null));
        var outside = Path.Combine(tmp.Path, "ailleurs");
        Assert.Equal(outside, store.StoredProjectPath(outside));   // hors de la roadmap : gardé en absolu
    }

    [Fact]
    public async Task Release_with_a_note_then_a_colleague_resumes_where_it_was()
    {
        var (tmp, roadmap, baseDir, _) = Folders();
        using var _t = tmp;
        var store = new RoadmapStore(roadmap);
        var me = RoadmapStore.CurrentUser().Id;
        Directory.CreateDirectory(Path.Combine(roadmap, "Projets", "Gamma"));
        store.Update("2019-fr-bulle-gamma", 0, me, t => { t.Projet = @"Projets\Gamma"; return RoadmapRules.Take(t, me); }, "projet créé depuis l'IFC");
        var shell = new FakeShell { AskAnswer = ["pièces du 2e étage vérifiées, reste le sous-sol"] };
        var vm = Open(tmp, baseDir, shell);
        var gamma = vm.RoadmapItems.Single(i => i.Key == "2019-fr-bulle-gamma");
        Assert.True(gamma.CanRelease);
        Assert.Equal("Ouvrir", gamma.StartLabel);

        await vm.ReleaseRoadmapCommand.ExecuteAsync(gamma);
        gamma = vm.RoadmapItems.Single(i => i.Key == "2019-fr-bulle-gamma");
        Assert.True(gamma.IsToDo);
        Assert.True(gamma.IsStarted);                             // le projet créé est gardé
        Assert.True(Directory.Exists(Path.Combine(roadmap, "Projets", "Gamma")));
        Assert.Equal("Reprendre", gamma.StartLabel);
        Assert.StartsWith("libéré par", gamma.StatusDetail);
        Assert.Equal("libéré · pièces du 2e étage vérifiées, reste le sous-sol", gamma.LastRelease!.Note);

        await vm.ShowRoadmapHistoryCommand.ExecuteAsync(gamma);
        var report = shell.Messages.Single();
        Assert.Contains("reste le sous-sol", report);
        Assert.Contains("projet créé depuis l'IFC", report);
        Assert.Contains(Path.Combine(roadmap, "Projets", "Gamma"), report);

        // un collègue reprend : le projet passe « en cours » à son nom, l'historique continue
        var track = store.ReadTrack("2019-fr-bulle-gamma");
        Assert.True(store.Update("2019-fr-bulle-gamma", track.Revision, "alice", t => RoadmapRules.Take(t, "alice"), "repris là où il en était").Ok);
        track = store.ReadTrack("2019-fr-bulle-gamma");
        Assert.Equal(("alice", @"Projets\Gamma", 3), (track.PrisPar, track.Projet, track.Historique.Count));
    }

    [Fact]
    public async Task A_project_created_from_the_roadmap_can_be_released_from_the_home_list()
    {
        var (tmp, roadmap, baseDir, _) = Folders();
        using var _t = tmp;
        var store = new RoadmapStore(roadmap);
        var me = RoadmapStore.CurrentUser().Id;
        var dir = Directory.CreateDirectory(Path.Combine(roadmap, "Projets", "Gamma")).FullName;
        store.Update("2019-fr-bulle-gamma", 0, me, t => { t.Projet = @"Projets\Gamma"; return RoadmapRules.Take(t, me); });
        var vm = Open(tmp, baseDir, new FakeShell { AskAnswer = [""] });
        vm.CloseRoadmapCommand.Execute(null);
        var recent = new RecentItem(new RecentProject { Path = dir, Name = "Gamma" }, ProjectStatus.InProgress);
        Assert.True(recent.FromRoadmap);
        await vm.ReleaseFromHomeCommand.ExecuteAsync(recent);
        var track = store.ReadTrack("2019-fr-bulle-gamma");
        Assert.Equal((RoadmapStatus.ToDo, "libéré", @"Projets\Gamma"), (track.Etat, track.Historique[^1].Note, track.Projet));
        Assert.False(vm.IsRoadmap);                               // on reste sur l'accueil
    }

    [Fact]
    public async Task The_home_list_shows_my_roadmap_projects_and_drops_them_once_released()
    {
        var (tmp, roadmap, baseDir, _) = Folders();
        using var _t = tmp;
        var store = new RoadmapStore(roadmap);
        var me = RoadmapStore.CurrentUser().Id;
        foreach (var (key, name, who) in new[] { ("2019-fr-bulle-gamma", "Gamma", me), ("2018-vs-sion-zeta", "Zeta", "alice") })
        {
            var gen = Directory.CreateDirectory(Path.Combine(roadmap, "Projets", name, "generation")).FullName;
            File.WriteAllText(Path.Combine(gen, "rapport.json"), $$"""{"project": "{{name}}", "source": "x.ifc", "spaces": []}""");
            store.Update(key, 0, who, t => { t.Projet = $@"Projets\{name}"; return RoadmapRules.Take(t, who); });
        }
        // avant le 07.12.2026, générer depuis la roadmap faisait de Roadmap\Projets le dossier personnel : il est rétabli
        var settings = new AppSettings { BenchmarkFolder = baseDir, GenerationFolder = Path.Combine(roadmap, "Projets") };
        var vm = new MainViewModel(new FakeShell { AskAnswer = [""] }, new AppPaths(tmp.Path, tmp.Path), settings, enginePath: null);
        Assert.Equal("", settings.GenerationFolder);
        var gamma = Assert.Single(vm.Recents, r => r.FromRoadmap);   // le mien ; celui d'alice n'y est pas
        Assert.Equal("Gamma", gamma.Name);

        await vm.ReleaseFromHomeCommand.ExecuteAsync(gamma);
        Assert.DoesNotContain(vm.Recents, r => r.FromRoadmap);    // tout de suite, sans relancer ni rafraîchir
        Assert.True(Directory.Exists(Path.Combine(roadmap, "Projets", "Gamma")));   // rien n'est supprimé

        // repris puis libéré depuis la page roadmap : l'accueil suit aussi tout de suite
        var track = store.ReadTrack("2019-fr-bulle-gamma");
        store.Update("2019-fr-bulle-gamma", track.Revision, me, t => RoadmapRules.Take(t, me));
        vm.OpenRoadmapCommand.Execute(null);
        Assert.Contains(vm.Recents, r => r.FromRoadmap);
        await vm.ReleaseRoadmapCommand.ExecuteAsync(vm.RoadmapItems.Single(i => i.Key == "2019-fr-bulle-gamma"));
        Assert.DoesNotContain(vm.Recents, r => r.FromRoadmap);
    }

    [Fact]
    public void Missing_inventory_says_what_to_do()
    {
        var (tmp, roadmap, baseDir, _) = Folders();
        using var _t = tmp;
        File.Delete(Path.Combine(roadmap, "inventaire.json"));
        File.WriteAllText(Path.Combine(roadmap, "roadmap.json"), "{}");
        var vm = Open(tmp, baseDir, new FakeShell());
        Assert.Contains("Mettre à jour l'inventaire", vm.RoadmapError);
        Assert.Empty(vm.RoadmapItems);
    }
}
