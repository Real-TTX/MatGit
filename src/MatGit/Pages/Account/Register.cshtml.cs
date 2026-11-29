using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace MatGit.Pages.Account;

/// <summary>
/// Registering: the name in the addresses (<c>/name/repository</c>), the display name, the address and a password. The first account of an installation is its
/// administrator; later accounts only while the administrator keeps the registration open.
/// </summary>
[EnableRateLimiting("signin")]
[AlwaysOpen]
public sealed class RegisterModel(AppDbContext db, PasswordService passwords, SessionService sessions) : PageModel
{
    [BindProperty] public string UserName { get; set; } = string.Empty;

    [BindProperty] public string DisplayName { get; set; } = string.Empty;

    [BindProperty] public string Email { get; set; } = string.Empty;

    [BindProperty] public string Password { get; set; } = string.Empty;

    [BindProperty] public string TimeZone { get; set; } = "Europe/Berlin";

    public bool First { get; private set; }

    public bool Open { get; private set; }

    private async Task LoadAsync()
    {
        First = !await Accounts.AnyUserAsync(db);
        Open = First || (await SettingsStore.LoadAsync(db)).RegistrationOpen;
    }

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostAsync()
    {
        await LoadAsync();
        if (!Open)
        {
            return Page();
        }

        var (user, error) = await Accounts.RegisterAsync(db, passwords, Email, UserName, DisplayName, Password, TimeZone, language: Languages.Current);
        if (user is null)
        {
            ModelState.AddModelError(error!.Field, error.Message);
            return Page();
        }

        await sessions.SignInAsync(HttpContext, user, remember: true);
        TempData["Flash"] = Text.T("Account.Register.Welcome");
        return LocalRedirect("/Overview");
    }
}
