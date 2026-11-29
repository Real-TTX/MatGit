using MatGit.Controls;
using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Account.Keys;

/// <summary>
/// An SSH key: a new one (the public key pasted, a name, what it may; the name may stay empty and takes the comment of the key), or one that exists (its name and
/// what it may; its type, fingerprint and when it was used; Delete ends it at once).
/// </summary>
public sealed class EditModel(AppDbContext db) : AppPageModel
{
    [BindProperty(SupportsGet = true)] public long? Id { get; set; }

    [BindProperty] public string Name { get; set; } = string.Empty;

    [BindProperty] public string Key { get; set; } = string.Empty;

    [BindProperty] public TokenScope Scope { get; set; } = TokenScope.Write;

    public SshKeyRow? Existing { get; private set; }

    public List<Choice> Scopes { get; } =
    [
        new(nameof(TokenScope.Write), Text.T("Tokens.Scope.Write"), Text.T("Tokens.Scope.Write.Hint")),
        new(nameof(TokenScope.Read), Text.T("Tokens.Scope.Read"), Text.T("Tokens.Scope.Read.Hint")),
    ];

    public async Task<IActionResult> OnGetAsync()
    {
        if (Id is { } id)
        {
            Existing = await SshKeys.GetAsync(db, UserId, id, HttpContext.RequestAborted);
            if (Existing is null)
            {
                return NotFound();
            }

            Name = Existing.Name;
            Scope = Existing.Scope;
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (Id is { } id)
        {
            Existing = await SshKeys.GetAsync(db, UserId, id, ct);
            if (Existing is null)
            {
                return NotFound();
            }

            if (await SshKeys.UpdateAsync(db, Actor, id, Name, Scope, ct) is { } problem)
            {
                ModelState.AddModelError(problem.Field, problem.Message);
                return Page();
            }

            Flash(Text.T("Common.SavedNamed", Name.Trim()));
            return LocalRedirect("/Account/Keys");
        }

        var (added, error) = await SshKeys.AddAsync(db, Actor, Name, Key, Scope, ct);
        if (added is null)
        {
            // a private key that was pasted by mistake is not shown back in the form
            if (SshKeys.Parse(Key).Problem == SshKeyProblem.PrivateKey)
            {
                ModelState.Remove(nameof(Key));
                Key = string.Empty;
            }

            ModelState.AddModelError(error!.Field, error.Message);
            return Page();
        }

        Flash(Text.T("Keys.Added.Flash", added.Name));
        return LocalRedirect("/Account/Keys");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (Id is not { } id || !await SshKeys.DeleteAsync(db, UserId, id, HttpContext.RequestAborted))
        {
            return NotFound();
        }

        Flash(Text.T("Keys.Deleted"));
        return LocalRedirect("/Account/Keys");
    }
}
