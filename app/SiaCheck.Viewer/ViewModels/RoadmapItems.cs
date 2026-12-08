using System.IO;
using SiaCheck.Viewer.Services;

namespace SiaCheck.Viewer.ViewModels;

/// <summary>Une ligne du module Roadmap : le projet de l'inventaire et son suivi partagé.</summary>
public sealed class RoadmapItem(RoadmapProject project, RoadmapTrack track, bool conflict, string me,
                                IReadOnlyDictionary<string, string> names, IReadOnlyList<RoadmapMember> team,
                                string? projectDir = null)
{
    public RoadmapProject Project { get; } = project;
    public RoadmapTrack Track { get; } = track;
    public bool HasConflict { get; } = conflict;

    public string Key => Project.Cle;
    public string Name => Project.Nom;
    public string Origin => Project.Origine.Length > 0 ? Project.Origine : "—";
    public string Code => Project.Code;

    /// <summary>Catégorie courte, en pastille : Treegram, BIM OK, Plan, Minimum.</summary>
    public string Category => Project.Categorie switch
    {
        "Projet Treegram" => "Treegram",
        "Projet BIM OK" => "BIM OK",
        "Projet Plan" => "Plan",
        _ => "Minimum",
    };

    /// <summary>Précision de l'état roadmap : « IFC ATTIC », « IFC ATTIC à exporter », « à compléter par les plans ».</summary>
    public string CategoryDetail
    {
        get
        {
            var i = Project.Etat.IndexOf(" (", StringComparison.Ordinal);
            return i < 0 ? "" : Project.Etat[(i + 2)..].TrimEnd(')');
        }
    }

    /// <summary>
    /// Valeurs des colonnes IFC, plans et infos, avec leur niveau (coche, avertissement, à exporter, pâle). La précision
    /// déjà donnée par la colonne Précision n'est pas répétée : « Oui (IFC ATTIC) » → « Oui », « IFC ATTIC à exporter » →
    /// « À exporter ». Une parenthèse (« auteur non précisé ») passe en petit sous la valeur.
    /// </summary>
    public RoadmapValue IfcValue => (Project.Ifc switch
    {
        "IFC ATTIC à exporter" => new("À exporter", "affaire Easy-KUTCH", "todo"),
        "Oui (IFC ATTIC)" => new("Oui", "IFC ATTIC", "ok"),
        var v => RoadmapValue.Of(v, ok: x => x.StartsWith("Oui"), warn: x => x is "Sans pièces" or "À vérifier"),
    }) with { Kind = "ifc" };
    public RoadmapValue PlansValue => RoadmapValue.Of(Project.Plans, ok: v => v.StartsWith("Oui"), warn: v => v is "Partiel" or "Scans") with { Kind = "plans" };
    public RoadmapValue InfosValue => RoadmapValue.Of(Project.Infos, ok: v => v.StartsWith("Oui"), warn: v => v == "Partiel") with { Kind = "infos" };

    public string Ifc => Project.Ifc;
    public string Plans => Project.Plans;
    public string Infos => Project.Infos;
    public string Remarks => Project.Remarques;
    public string Notes => Project.Notes;

    public RoadmapStatus Status => Track.Etat;
    public bool IsToDo => Status == RoadmapStatus.ToDo;
    public bool IsInProgress => Status == RoadmapStatus.InProgress;
    public bool IsDone => Status == RoadmapStatus.Done;
    public bool IsDiscarded => Status == RoadmapStatus.Discarded;
    public bool CanReopen => IsDone || IsDiscarded;
    public bool IsMine => string.Equals(Track.PrisPar, me, StringComparison.OrdinalIgnoreCase)
                          || (Track.PrisPar is null && string.Equals(Track.AssigneA, me, StringComparison.OrdinalIgnoreCase));
    /// <summary>Pris par quelqu'un d'autre : Démarrer est refusé.</summary>
    public bool IsTakenByOther => IsInProgress && Track.PrisPar is { } p && !string.Equals(p, me, StringComparison.OrdinalIgnoreCase);
    /// <summary>En cours, par moi : le bouton « Libérer » est sur la ligne (pour un autre, clic droit seulement).</summary>
    public bool CanRelease => IsInProgress && !IsTakenByOther;
    /// <summary>Libre, mais déjà commencé : le projet créé attend d'être repris.</summary>
    public bool IsStarted => IsToDo && CreatedProject is not null;
    public bool HasHistory => Track.Historique.Count > 0;
    /// <summary>Nom de la personne qui traite le projet (vide s'il est libre).</summary>
    public string TakenBy => Track.PrisPar is { } p ? NameOf(p) : "";

    public string StatusLabel => Status switch
    {
        RoadmapStatus.InProgress => "En cours",
        RoadmapStatus.Done => "Traité",
        RoadmapStatus.Discarded => "Écarté",
        _ => "À traiter",
    };

    /// <summary>Sous le statut : « par Prénom Nom », « assigné à … », la raison d'un projet écarté.</summary>
    public string StatusDetail => Status switch
    {
        RoadmapStatus.InProgress when Track.PrisPar is { } p => $"par {NameOf(p)}",
        RoadmapStatus.Discarded => Track.Raison ?? "",
        RoadmapStatus.ToDo when Track.AssigneA is { } a => $"assigné à {NameOf(a)}",
        RoadmapStatus.ToDo when IsStarted => LastRelease is { } e ? $"libéré par {NameOf(e.Par)}" : "déjà commencé",
        _ => "",
    };

    public string Since => Track.Depuis is { } d ? d.ToString("dd.MM.yyyy") : "";

    public string StatusTooltip
    {
        get
        {
            var lines = new List<string> { StatusLabel + (StatusDetail.Length > 0 ? " · " + StatusDetail : "") };
            if (Track.Depuis is { } d) lines.Add($"depuis le {d:dd.MM.yyyy HH:mm}");
            if (Track.AssigneA is { } a && Status != RoadmapStatus.ToDo) lines.Add($"assigné à {NameOf(a)}");
            if (HasConflict) lines.Add("Conflit OneDrive : deux versions du suivi existent ; la plus récente est affichée.");
            if (IsStarted) lines.Add("Projet déjà créé : « Reprendre » repart du travail fait.");
            lines.AddRange(HistoryLines.Take(5));
            if (Track.Historique.Count > 5) lines.Add("… historique complet : clic droit, « Historique »");
            return string.Join("\n", lines);
        }
    }

    /// <summary>Dernière libération (« libéré · où j'en suis ») : qui, et la note laissée à l'équipe.</summary>
    public RoadmapEvent? LastRelease =>
        Track.Historique.LastOrDefault(e => e.Etat == RoadmapStatus.ToDo && e.Note.StartsWith("libéré", StringComparison.Ordinal));

    /// <summary>Historique, le plus récent d'abord : « 07.12.2026 10:30 · en cours · Prénom Nom · projet créé ».</summary>
    public IEnumerable<string> HistoryLines =>
        Track.Historique.AsEnumerable().Reverse()
            .Select(e => $"{e.Date:dd.MM.yyyy HH:mm} · {Label(e.Etat)} · {NameOf(e.Par)}{(e.Note.Length > 0 ? " · " + e.Note : "")}");

    /// <summary>
    /// Fiche « Historique » : où en est le projet (statut, projet créé et sa dernière modification), puis tout
    /// l'historique du suivi, avec les notes laissées à chaque libération.
    /// </summary>
    public string HistoryReport
    {
        get
        {
            var lines = new List<string> { $"Statut : {StatusLabel}{(StatusDetail.Length > 0 ? " · " + StatusDetail : "")}" };
            if (CreatedProject is { } dir)
            {
                lines.Add($"Projet créé : {dir}");
                if (WorkProgress(dir) is { } progress) lines.Add($"Avancement : {progress}");
                if (LastWork(dir) is { } w) lines.Add($"Dernière modification du projet : {w:dd.MM.yyyy HH:mm}");
            }
            else if (Track.Projet is { Length: > 0 } p) lines.Add($"Projet noté, mais introuvable sur ce poste : {p}");
            lines.Add("");
            lines.Add(Track.Historique.Count == 0 ? "Aucun événement pour l'instant." : "Historique (le plus récent d'abord) :");
            lines.AddRange(HistoryLines.Select(l => "• " + l));
            return string.Join("\n", lines);
        }
    }

    /// <summary>
    /// Avancement d'un projet généré : espaces tranchés sur ceux à trancher. Les décisions sont rangées dans le dossier
    /// du projet (generation\decisions.json) : celui qui reprend le projet les retrouve. null pour un autre projet.
    /// </summary>
    internal static string? WorkProgress(string dir)
    {
        try
        {
            if (!SiaCheck.Viewer.Models.GenerationReport.Exists(dir)) return null;
            var report = SiaCheck.Viewer.Models.GenerationReport.Load(dir);
            var state = SiaCheck.Viewer.Models.GenerationState.Of(report, SiaCheck.Viewer.Models.GenerationDecision.Load(dir));
            var doubtful = report.Spaces.Count(s => s.IsDoubtful);
            return $"{report.Spaces.Count} espaces générés · {doubtful - state.ToDecide} tranchés sur {doubtful} à trancher";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>Fichier le plus récent du projet créé (le dossier et son sous-dossier generation).</summary>
    private static DateTime? LastWork(string dir)
    {
        try
        {
            var gen = Path.Combine(dir, "generation");
            var files = Directory.EnumerateFiles(dir).Concat(Directory.Exists(gen) ? Directory.EnumerateFiles(gen) : []);
            var last = files.Select(File.GetLastWriteTime).DefaultIfEmpty(DateTime.MinValue).Max();
            return last > DateTime.MinValue ? last : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Projet SIA Check déjà créé pour ce projet de la roadmap (Démarrer l'ouvre).</summary>
    public string? CreatedProject => (projectDir ?? Track.Projet) is { Length: > 0 } p && Directory.Exists(p) ? p : null;
    public bool HasServerFolder => Project.Chemin.Length > 0;
    public bool HasEasyKutch => Project.Easykutch is not null;
    public bool HasIfc => Project.IfcRetenu is not null;
    /// <summary>IFC avec pièces et niveaux : Démarrer crée le projet de génération (V4).</summary>
    public bool CanGenerate => Project.IfcRetenu?.Exploitable == true;

    /// <summary>Bouton de la ligne : Démarrer, Continuer (en cours, par moi) ou Ouvrir (projet créé).</summary>
    public string StartLabel => IsStarted ? "Reprendre" : CreatedProject is not null ? "Ouvrir" : IsInProgress ? "Continuer" : "Démarrer";
    /// <summary>Le bouton est montré pour un projet traitable, libre ou à moi ; toujours pour ouvrir un projet créé.</summary>
    public bool ShowStart => !IsTakenByOther && (CreatedProject is not null
                             || (!IsDone && !IsDiscarded && Category != "Minimum"));

    /// <summary>Ce que fait Démarrer, en infobulle du bouton.</summary>
    public string StartTooltip =>
        IsTakenByOther ? $"En traitement par {NameOf(Track.PrisPar!)}"
        : IsStarted ? $"Reprendre le projet là où il en est (il passe « en cours » à votre nom) : {CreatedProject}"
        : CreatedProject is not null ? $"Ouvrir le projet créé : {CreatedProject}"
        : CanGenerate ? $"Prendre le projet et créer le projet SIA Check depuis l'IFC {Project.IfcRetenu!.Fichier}"
        : HasEasyKutch ? "Prendre le projet et ouvrir le dossier de l'affaire Easy-KUTCH (IFC ATTIC à exporter)"
        : HasServerFolder ? "Prendre le projet et ouvrir son dossier sur le serveur"
        : "Prendre le projet";

    /// <summary>Personnes à qui assigner le projet (menu « Assigner à »).</summary>
    public IEnumerable<RoadmapAssignChoice> AssignChoices =>
        team.Select(m => new RoadmapAssignChoice(this, m.Id, m.Nom, string.Equals(m.Id, Track.AssigneA, StringComparison.OrdinalIgnoreCase)))
            .Append(new RoadmapAssignChoice(this, null, "Personne", Track.AssigneA is null));

    /// <summary>Texte cherché par le filtre : nom, dossier, code, origine, remarques.</summary>
    public bool Matches(string text) =>
        text.Length == 0 || new[] { Project.Nom, Project.Dossier, Project.Code, Project.Origine, Project.Treegram, Project.Remarques }
            .Any(s => s.Contains(text, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>
    /// Identité préremplie de la fiche projet. La carte d'identité repérée au scan (fiche d'ouverture, liste HRS) prime ;
    /// à défaut, le nom de la ligne « Commune · Nom (VD, 2020) » donne nom, commune et canton. Typologie et type
    /// d'intervention ne sont proposés que s'ils se déduisent sans ambiguïté et figurent dans les listes du MDP.
    /// </summary>
    public MdpProject Identity(IdentityLists? lists = null)
    {
        lists ??= IdentityLists.Default;
        var id = Project.Identite ?? new RoadmapIdentity();
        var name = Project.Nom;
        var paren = name.LastIndexOf(" (", StringComparison.Ordinal);
        if (paren > 0) name = name[..paren];
        var parts = name.Split(" · ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var commune = parts.Length > 1 ? parts[0] : "";
        var project = parts.Length > 1 ? string.Join(" ", parts[1..]) : name;
        return new MdpProject
        {
            Id = Project.Code,
            Name = Or(id.Nom, project),
            Commune = Or(id.Commune, commune),
            Canton = Or(id.Canton, Project.Canton),
            Adresse = id.Adresse,
            Terrain = id.Terrain,
            Typologie = Pick(lists.Typologies, RoadmapIdentityRules.Typology(id)),
            Intervention = Pick(lists.Interventions, RoadmapIdentityRules.Intervention(id.TypeProjet)),
        };
    }

    private static string Or(string a, string b) => a.Length > 0 ? a : b;

    /// <summary>Valeur de la liste du MDP qui correspond (même début, sans accents ni casse) ; vide sinon.</summary>
    private static string Pick(IReadOnlyList<string> list, string value)
    {
        if (value.Length == 0) return "";
        var key = RoadmapIdentityRules.Fold(value.Split(" (")[0]);
        return list.FirstOrDefault(x => RoadmapIdentityRules.Fold(x.Split(" (")[0]) == key) ?? "";
    }

    private string NameOf(string login) => names.TryGetValue(login, out var n) ? n : login;

    internal static string Label(RoadmapStatus s) => s switch
    {
        RoadmapStatus.InProgress => "en cours",
        RoadmapStatus.Done => "traité",
        RoadmapStatus.Discarded => "écarté",
        _ => "à traiter",
    };
}

/// <summary>Valeur d'une colonne de la roadmap : texte et niveau « ok », « warn » ou « no ».</summary>
public sealed record RoadmapValue(string Text, string Detail, string Level)
{
    /// <summary>Colonne : « ifc », « plans » ou « infos » (choisit le logo et sa couleur).</summary>
    public string Kind { get; init; } = "";
    /// <summary>Logo en couleur : disponible, ou IFC ATTIC à exporter.</summary>
    public bool IsAvailable => Level is "ok" or "todo";

    /// <summary>Infobulle du logo : « Plans PDF : Oui (auteur non précisé) », « Maquette IFC : pas disponible ».</summary>
    public string Tooltip
    {
        get
        {
            var what = Kind switch { "ifc" => "Maquette IFC", "plans" => "Plans PDF", _ => "Infos carte d'identité" };
            var value = Level == "no" ? "pas disponible" : Text + (Detail.Length > 0 ? $" ({Detail})" : "");
            return $"{what} : {value}";
        }
    }

    /// <summary>« Oui (auteur non précisé) » → « Oui » et, en petit, « auteur non précisé ».</summary>
    public static RoadmapValue Of(string text, Func<string, bool> ok, Func<string, bool> warn)
    {
        var level = ok(text) ? "ok" : warn(text) ? "warn" : "no";
        var i = text.IndexOf(" (", StringComparison.Ordinal);
        return i > 0 && text.EndsWith(')') ? new(text[..i], text[(i + 2)..^1], level) : new(text, "", level);
    }
}

/// <summary>
/// Typologie et type d'intervention déduits de la carte d'identité repérée au scan. Dans le doute, rien : la personne
/// qui crée le projet complète la fiche.
/// </summary>
public static class RoadmapIdentityRules
{
    /// <summary>Minuscules sans accents : « Hôtel » → « hotel ».</summary>
    public static string Fold(string s)
    {
        var d = s.Normalize(System.Text.NormalizationForm.FormD);
        return new string(d.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c)
                                        != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray())
            .ToLowerInvariant().Trim();
    }

    private static bool Has(string folded, params string[] words) =>
        words.Any(w => System.Text.RegularExpressions.Regex.IsMatch(folded, $@"(?<![a-z]){w}"));

    /// <summary>
    /// Typologie du MDP (libellés de la liste par défaut) : type de bâtiment de la fiche d'ouverture d'abord (école,
    /// hôtel, EMS…), puis logement seul ou mixte d'après le type, l'unité de référence et les affectations de la liste HRS.
    /// </summary>
    public static string Typology(RoadmapIdentity id)
    {
        var t = Fold(id.TypeBatiment);
        var u = Fold(id.UniteRef);
        var a = Fold(id.Affectation);
        if (Has(t, "ecole", "scolaire", "college", "gymnase", "creche", "formation") || (t.Length == 0 && Has(u, "classe")))
            return "Ecole";
        if (Has(t, "ems\\b", "etablissement medico")) return "EMS";
        if (Has(t, "hopital", "clinique", "sante", "medical")) return "Santé";
        if (Has(t, "hotel") && !Has(t, "mixte", "logement")) return "Hôtel";
        if (Has(t, "sport", "piscine", "patinoire", "stade")) return "Sport";
        if (Has(t, "centre commercial")) return "Centre commercial";
        var activities = Has(t, "bureau", "administr", "commerc", "activite", "artisan");
        if (Has(t, "industri", "entrepot", "logistique", "usine") && !activities) return "Industriel";
        var housing = Has(t, "logement", "habitation", "residenti", "appartement", "villa")
                      || Has(u, "logement", "appartement", "apparement", "app\\b", "villa")
                      || Has(a, "logement") || id.Logements.Length > 0;
        var others = Has(t, "mixte", "commerc", "bureau", "administr", "activite", "artisan")
                     || Has(u, "chambre", "bureau", "commerc", "lit")
                     || Has(a, "admin", "commerce", "industriel", "autres");
        if (housing) return others ? "Logement Mixte (>10% autres affectations)" : "Logement (100-90% SU)";
        if (activities || (t.Length == 0 && Has(a, "admin", "commerce")))
            return "Activités (Bureaux, Artisanat, Commerce)";
        return t.Length == 0 && a == "industriel" ? "Industriel" : "";
    }

    /// <summary>
    /// Type d'intervention d'après le « Type de projet » : construction seule ou rénovation seule. « Construction /
    /// Assainissement » est l'intitulé du modèle de fiche, pas un choix : rien.
    /// </summary>
    public static string Intervention(string typeProjet)
    {
        var t = Fold(typeProjet);
        var neuf = Has(t, "construction", "neuf", "nouve");
        var reno = Has(t, "renov", "assain", "transform", "rehabilit");
        return neuf && !reno ? "Nouvelle construction" : reno && !neuf ? "Renovation" : "";
    }
}

/// <summary>Une entrée du menu « Assigner à » d'une ligne.</summary>
public sealed record RoadmapAssignChoice(RoadmapItem Item, string? Login, string Name, bool IsCurrent);

/// <summary>Option d'un filtre de la roadmap (valeur, libellé avec son compte).</summary>
public sealed record RoadmapFilterOption(string Value, string Label)
{
    public override string ToString() => Label;
}
