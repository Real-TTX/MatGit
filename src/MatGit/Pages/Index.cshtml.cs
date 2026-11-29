using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages;

/// <summary>The start page: for a visitor what MatGit is (and Explore, unless the installation asks everybody to sign in), for a signed-in person straight to the overview.</summary>
[AlwaysOpen]
public sealed class IndexModel : AppPageModel
{
    public bool RegistrationOpen { get; private set; }

    public bool CanExplore { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (SignedIn)
        {
            return LocalRedirect("/Overview");
        }

        var settings = await SettingsStore.LoadAsync(Db, HttpContext.RequestAborted);
        RegistrationOpen = !await Accounts.AnyUserAsync(Db, HttpContext.RequestAborted) || settings.RegistrationOpen;
        CanExplore = !settings.RequireSignIn;
        return Page();
    }
}
