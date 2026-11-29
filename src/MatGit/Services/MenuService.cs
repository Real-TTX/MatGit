using MatGit.Data;

namespace MatGit.Services;

/// <summary>What the menu shows: the repositories the person worked on last, their organizations, how many issues wait for them.</summary>
public sealed class MenuModel
{
    public IReadOnlyList<RepoRow> Repositories { get; init; } = [];

    public IReadOnlyList<(string Name, string Display)> Organizations { get; init; } = [];

    /// <summary>Open issues and pull requests assigned to the person.</summary>
    public int Assigned { get; init; }

    public bool SignedIn { get; init; }
}

/// <summary>One menu of the switcher at the foot of the menu.</summary>
public sealed record MenuArea(string Id, string Title, string Icon);

/// <summary>The menu of the shell: the areas of the switcher and what the menu lists (asked of the business layer once per request).</summary>
public sealed class MenuService(AppDbContext db, Git.RepositoryStore store, CurrentUser me)
{
    private MenuModel? _model;

    /// <summary>The menus of the switcher: the code, the settings of the person and, for an administrator, the administration.</summary>
    public static IReadOnlyList<MenuArea> Areas(bool signedIn, bool admin)
    {
        var list = new List<MenuArea> { new("code", Localization.Text.T("Shell.Area.Code"), "git") };
        if (signedIn)
        {
            list.Add(new MenuArea("settings", Localization.Text.T("Settings.Title"), "settings"));
        }

        if (admin)
        {
            list.Add(new MenuArea("admin", Localization.Text.T("Admin.Title"), "shield"));
        }

        return list;
    }

    /// <summary>The menu a page belongs to, by its address.</summary>
    public static string AreaOf(string? path)
    {
        path ??= "/";
        bool Under(string prefix) => path.Equals(prefix, StringComparison.OrdinalIgnoreCase) || path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);
        if (Under("/Admin"))
        {
            return "admin";
        }

        return Under("/Account") ? "settings" : "code";
    }

    public async Task<MenuModel> GetAsync()
    {
        if (_model is not null)
        {
            return _model;
        }

        var actor = me.Actor;
        if (!actor.IsSignedIn)
        {
            return _model = new MenuModel();
        }

        var c = new GitContext(db, store);
        var recent = await Services.Repositories.ListAsync(c, actor, new RepoCriteria(null, null, null, "updated", true, 1, 6, OnlyMine: true));
        var orgs = await Services.Organizations.MineAsync(db, actor, null, false);
        var assigned = await Dashboard.AssignedOpenAsync(c, actor);
        _model = new MenuModel
        {
            Repositories = recent.Items,
            Organizations = orgs.Select(o => (o.Row.Name, o.Row.DisplayName)).ToList(),
            Assigned = assigned,
            SignedIn = true,
        };
        return _model;
    }
}
