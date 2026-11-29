using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;
using MatGit.Services.Git;

namespace MatGit.Pages.Account.Keys;

/// <summary>
/// The SSH keys of the person (git over SSH signs in with them): name, type and fingerprint, what it may, when it was last used; search and sort above. Under it how
/// to make a key and use it, and the fingerprints of the server to compare the first time.
/// </summary>
public sealed class IndexModel(AppDbContext db, SshServer ssh) : AppPageModel
{
    public ToolbarModel Toolbar { get; private set; } = null!;

    public List<SshKeyRow> Items { get; private set; } = [];

    /// <summary>Git over SSH runs (else the page says so, and that HTTPS works).</summary>
    public bool SshRunning => ssh.IsRunning;

    public IReadOnlyList<SshHostKey> HostKeys => ssh.HostKeys;

    /// <summary>The commands of the card "How to use it": make a key, show it, test it, clone.</summary>
    public List<(string Label, string Command)> Commands { get; private set; } = [];

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        var search = ListQuery.Text(Request, "q");
        var sort = ListQuery.Text(Request, "sort") is "name" or "used" ? ListQuery.Text(Request, "sort")! : "created";
        var desc = ListQuery.Descending(Request);
        var all = await SshKeys.ListAsync(db, UserId, ct);
        IEnumerable<SshKeyRow> rows = string.IsNullOrEmpty(search)
            ? all
            : all.Where(k => k.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || k.Fingerprint.Contains(search, StringComparison.Ordinal));
        rows = sort switch
        {
            "name" => desc ? rows.OrderByDescending(k => k.Name) : rows.OrderBy(k => k.Name),
            "used" => desc ? rows.OrderBy(k => k.LastUsed) : rows.OrderByDescending(k => k.LastUsed),
            _ => desc ? rows.OrderBy(k => k.Created) : rows.OrderByDescending(k => k.Created),
        };
        Items = [.. rows];
        Toolbar = new ToolbarModel
        {
            Id = "keys",
            Action = "/Account/Keys",
            Label = Text.T("Keys.Title"),
            Search = search,
            SearchField = true,
            SearchPlaceholder = Text.T("Keys.Search"),
            SortOptions = [new("created", Text.T("Keys.Added")), new("name", Text.T("Common.Name")), new("used", Text.T("Tokens.LastUsed"))],
            Sort = sort,
            Descending = desc,
            DefaultSort = "created",
            Total = all.Count,
            Matching = Items.Count,
            Noun = Text.T("Keys.Many"),
            NounOne = Text.T("Keys.One"),
        };

        var port = await ssh.PublicPortAsync(db, ct);
        var userName = Me.Snapshot?.UserName ?? string.Empty;
        Commands =
        [
            (Text.T("Keys.HowTo.Make"), "ssh-keygen -t ed25519"),
            (Text.T("Keys.HowTo.Show"), "cat ~/.ssh/id_ed25519.pub"),
            (Text.T("Keys.HowTo.Test"), SshServer.TestCommand(BaseUrl, ssh.User, port)),
            (Text.T("Keys.HowTo.Clone"), "git clone " + SshServer.CloneUrl(BaseUrl, ssh.User, port, $"{userName}/<repository>")),
        ];
    }
}
