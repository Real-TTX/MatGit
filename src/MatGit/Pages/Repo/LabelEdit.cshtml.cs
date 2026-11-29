using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>A label of a repository, new or changed (people who may write): name, colour, description; Delete at the end.</summary>
public sealed class LabelEditModel : RepoPageModel
{
    [BindProperty(SupportsGet = true)] public long? Id { get; set; }

    [BindProperty] public string Name { get; set; } = string.Empty;

    [BindProperty] public string Colour { get; set; } = "#1f75cb";

    [BindProperty] public string Description { get; set; } = string.Empty;

    public override string Tab => "issues";

    public bool IsNew => Id is null;

    protected override async Task<IActionResult?> LoadAsync()
    {
        if (!Repo.CanWrite)
        {
            return NotFound();
        }

        if (Id is { } id && HttpMethods.IsGet(Request.Method))
        {
            if (await Labels.GetAsync(Git, Repo, id, HttpContext.RequestAborted) is not { } label)
            {
                return NotFound();
            }

            Name = label.Name;
            Colour = label.Colour;
            Description = label.Description ?? string.Empty;
        }

        return null;
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var (saved, errors) = await Labels.SaveAsync(Git, Actor, Repo, Id, Name, Colour, Description, HttpContext.RequestAborted);
        if (saved is null)
        {
            AddErrors(errors);
            return Page();
        }

        Flash(Text.T(IsNew ? "Common.CreatedNamed" : "Common.SavedNamed", Name.Trim()));
        return LocalRedirect($"{Repo.Url}/labels");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (Id is not { } id || !await Labels.DeleteAsync(Git, Repo, id, HttpContext.RequestAborted))
        {
            return NotFound();
        }

        Flash(Text.T("Common.DeletedNamed", Name));
        return LocalRedirect($"{Repo.Url}/labels");
    }
}
