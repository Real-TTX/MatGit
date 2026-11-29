using MatGit.Controls;
using MatGit.Localization;
using MatGit.Services;
using MatGit.Services.Mail;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Account;

/// <summary>
/// The profile: the name in the addresses (renaming it moves the addresses of the own repositories), the display name, what others read about the person, language,
/// time zone, the look, and mails about issues and pull requests (with MatSMTP). The theme button of the menu saves here too (handler Theme).
/// </summary>
public sealed class IndexModel(MailService mail) : AppPageModel
{
    [BindProperty] public string UserName { get; set; } = string.Empty;

    [BindProperty] public string DisplayName { get; set; } = string.Empty;

    [BindProperty] public string Description { get; set; } = string.Empty;

    [BindProperty] public string Website { get; set; } = string.Empty;

    [BindProperty] public string Location { get; set; } = string.Empty;

    [BindProperty] public string Language { get; set; } = string.Empty;

    [BindProperty] public string TimeZone { get; set; } = string.Empty;

    [BindProperty] public string Scheme { get; set; } = "standard";

    [BindProperty] public bool EmailNotifications { get; set; } = true;

    public string Email { get; private set; } = string.Empty;

    public bool MailAvailable => mail.IsConfigured;

    public List<Choice> Zones { get; } = Dates.ZoneIds.Select(z => new Choice(z, z.Replace('_', ' '))).ToList();

    public List<Choice> LanguageChoices { get; } = [new(string.Empty, Text.T("Common.Language.Auto")), .. Languages.Supported.Select(l => new Choice(l.Code, l.Name))];

    public List<Choice> Schemes { get; } =
    [
        new("standard", Text.T("Settings.Scheme.Standard")), new("paper", Text.T("Settings.Scheme.Paper")),
        new("contrast", Text.T("Settings.Scheme.Contrast")), new("oled", Text.T("Settings.Scheme.Oled")),
    ];

    protected override async Task<IActionResult?> BeforeAsync()
    {
        if (await Profiles.GetAsync(Db, UserId, HttpContext.RequestAborted) is not { } user)
        {
            return NotFound();
        }

        Email = user.Email;
        if (HttpMethods.IsGet(Request.Method))
        {
            UserName = user.UserName;
            DisplayName = user.DisplayName;
            Description = user.Description ?? string.Empty;
            Website = user.Website ?? string.Empty;
            Location = user.Location ?? string.Empty;
            Language = user.Language;
            TimeZone = user.TimeZone;
            Scheme = user.Scheme;
            EmailNotifications = user.EmailNotifications;
        }

        return null;
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var input = new ProfileInput(UserName, DisplayName, Description, Website, Location, Language, TimeZone, Scheme, EmailNotifications);
        var (saved, errors) = await Profiles.UpdateAsync(Db, UserId, input, HttpContext.RequestAborted);
        if (!saved)
        {
            AddErrors(errors);
            return Page();
        }

        var language = Languages.IsSupported(Language) ? Languages.Normalize(Language) : string.Empty;
        if (language.Length > 0)
        {
            Languages.SetCookie(Response, language, Request.IsHttps);
        }
        else
        {
            Response.Cookies.Delete(Languages.CookieName);
        }

        // the message is written in the language just chosen
        Flash(language.Length > 0 ? Languages.In(language, () => Text.T("Common.Saved")) : Text.T("Common.Saved"));
        return LocalRedirect("/Account");
    }

    /// <summary>The theme button of the menu (system, light, dark), saved per person.</summary>
    public async Task<IActionResult> OnPostThemeAsync(string theme)
    {
        if (await Profiles.SetThemeAsync(Db, UserId, theme))
        {
            SessionService.Invalidate();
        }

        return new NoContentResult();
    }
}
