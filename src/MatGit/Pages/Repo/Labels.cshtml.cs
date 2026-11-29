using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>The labels of a repository: the list for everybody who reads it; New label and Add the usual labels for people who may write.</summary>
public sealed class LabelsModel : RepoPageModel
{
    public override string Tab => "issues";

    public List<LabelRow> Items { get; private set; } = [];

    public ToolbarModel Toolbar { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync()
    {
        var search = ListQuery.Text(Request, "q");
        var all = await Labels.ListAsync(Git, Repo, null, HttpContext.RequestAborted);
        Items = search is null ? all : await Labels.ListAsync(Git, Repo, search, HttpContext.RequestAborted);
        Toolbar = new ToolbarModel
        {
            Id = "labels",
            Action = $"{Repo.Url}/labels",
            Label = Text.T("Labels.Title"),
            Search = search,
            SearchField = true,
            SearchPlaceholder = Text.T("Labels.Search"),
            Total = all.Count,
            Matching = Items.Count,
            Noun = Text.T("Labels.Many"),
            NounOne = Text.T("Labels.One"),
        };
        return Page();
    }

    public async Task<IActionResult> OnPostDefaultsAsync()
    {
        var added = await Labels.AddDefaultsAsync(Git, Repo, HttpContext.RequestAborted);
        Flash(Text.T("Labels.DefaultsAdded", added));
        return LocalRedirect($"{Repo.Url}/labels");
    }
}
