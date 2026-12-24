using System.Globalization;
using MatGit.Controls;
using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.MyRepos;

/// <summary>
/// A new repository for the person or one of their organizations: empty (to push into), with a first commit (README, .gitignore), or imported from an address
/// (GitHub, GitLab, Gitea … over https, with a user and a token for a private one). The fields of an import only show when it is chosen (FORM-04).
/// </summary>
public sealed class NewModel : AppPageModel
{
    [BindProperty(SupportsGet = true)] public long OwnerId { get; set; }

    [BindProperty] public string Name { get; set; } = string.Empty;

    [BindProperty] public string Description { get; set; } = string.Empty;

    [BindProperty] public bool IsPrivate { get; set; }

    [BindProperty] public string Start { get; set; } = "readme";

    [BindProperty] public string Gitignore { get; set; } = string.Empty;

    [BindProperty] public string DefaultBranch { get; set; } = "main";

    [BindProperty] public string ImportUrl { get; set; } = string.Empty;

    [BindProperty] public string ImportUsername { get; set; } = string.Empty;

    [BindProperty] public string ImportPassword { get; set; } = string.Empty;

    public List<Choice> Owners { get; private set; } = [];

    public List<Choice> Starts { get; } =
    [
        new("readme", Text.T("Repos.Start.Readme"), Text.T("Repos.Start.Readme.Hint")),
        new("empty", Text.T("Repos.Start.Empty"), Text.T("Repos.Start.Empty.Hint")),
        new("import", Text.T("Repos.Start.Import"), Text.T("Repos.Start.Import.Hint")),
    ];

    public List<Choice> Visibilities { get; } =
    [
        new("false", Text.T("Repos.Public"), Text.T("Repos.Public.Hint")),
        new("true", Text.T("Repos.Private"), Text.T("Repos.Private.Hint")),
    ];

    public List<Choice> Gitignores { get; } =
    [
        new(string.Empty, Text.T("Repos.Gitignore.None")),
        new("dotnet", ".NET"),
        new("node", "Node.js"),
        new("python", "Python"),
        new("java", "Java / Kotlin"),
        new("go", "Go"),
    ];

    protected override async Task<IActionResult?> BeforeAsync()
    {
        var owners = await Permissions.RepositoryOwnersAsync(Db, Actor, HttpContext.RequestAborted);
        Owners = owners.Select(o => new Choice(o.Id.ToString(CultureInfo.InvariantCulture), o.Name, o.Kind == OwnerKind.User ? Text.T("Owners.You") : o.FullName)).ToList();
        return null;
    }

    public async Task OnGetAsync()
    {
        if (OwnerId == 0 || Owners.All(o => o.Value != OwnerId.ToString(CultureInfo.InvariantCulture)))
        {
            OwnerId = Actor.OwnerId ?? 0;
        }

        if (Request.Query["start"] == "empty")
        {
            Start = "empty";
        }

        if (Request.Query["import"] == "1")
        {
            Start = "import";
        }

        DefaultBranch = (await SettingsStore.LoadAsync(Db, HttpContext.RequestAborted)).DefaultBranch;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var import = Start == "import";
        var input = new RepoInput(OwnerId, Name, Description, IsPrivate, Start == "readme", Start == "readme" ? Gitignore : string.Empty, DefaultBranch,
            import ? ImportUrl : string.Empty, import ? ImportUsername : string.Empty, import ? ImportPassword : string.Empty);
        if (import && string.IsNullOrWhiteSpace(ImportUrl))
        {
            ModelState.AddModelError(nameof(ImportUrl), Text.T("Repos.Import.Url"));
            return Page();
        }

        var (created, errors) = await Services.Repositories.CreateAsync(Git, Actor, input, HttpContext.RequestAborted);
        if (created is null)
        {
            AddErrors(errors);
            return Page();
        }

        Flash(Text.T(import ? "Repos.Imported" : "Common.CreatedNamed", created.FullName));
        return LocalRedirect(created.Url);
    }
}
