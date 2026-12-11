using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;
using MatGit.Services.Hooks;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>
/// A webhook, new or changed (administrators of the repository): the address, the secret (shown never again: empty keeps it), the events, active or not; Save, Back,
/// Test (a push of the last commit, or a ping), Delete at the end. Under the form the recent deliveries, each opening its request and answer.
/// </summary>
public sealed class WebhookEditModel : RepoPageModel
{
    [BindProperty(SupportsGet = true)] public long? Id { get; set; }

    [BindProperty] public string Address { get; set; } = string.Empty;

    [BindProperty] public string Secret { get; set; } = string.Empty;

    [BindProperty] public bool ClearSecret { get; set; }

    [BindProperty] public bool Push { get; set; } = true;

    [BindProperty] public bool IssueEvents { get; set; }

    [BindProperty] public bool PullRequests { get; set; }

    [BindProperty] public bool Comments { get; set; }

    [BindProperty] public bool Statuses { get; set; }

    [BindProperty] public bool IsActive { get; set; } = true;

    public override string Tab => "settings";

    public bool IsNew => Id is null;

    public WebhookRow? Existing { get; private set; }

    public List<DeliveryRow> Deliveries { get; private set; } = [];

    protected override async Task<IActionResult?> LoadAsync()
    {
        if (!Repo.CanAdmin)
        {
            return NotFound();
        }

        if (Id is { } id)
        {
            Existing = await Webhooks.GetAsync(Git, Repo, id, HttpContext.RequestAborted);
            if (Existing is null)
            {
                return NotFound();
            }

            Deliveries = await Webhooks.DeliveriesAsync(Git, Repo, id, 20, HttpContext.RequestAborted);
            if (HttpMethods.IsGet(Request.Method))
            {
                Address = Existing.Url;
                Push = Existing.Events.HasFlag(WebhookEvents.Push);
                IssueEvents = Existing.Events.HasFlag(WebhookEvents.Issues);
                PullRequests = Existing.Events.HasFlag(WebhookEvents.PullRequest);
                Comments = Existing.Events.HasFlag(WebhookEvents.IssueComment);
                Statuses = Existing.Events.HasFlag(WebhookEvents.Status);
                IsActive = Existing.IsActive;
            }
        }

        return null;
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var events = (Push ? WebhookEvents.Push : 0) | (IssueEvents ? WebhookEvents.Issues : 0) | (PullRequests ? WebhookEvents.PullRequest : 0)
                     | (Comments ? WebhookEvents.IssueComment : 0) | (Statuses ? WebhookEvents.Status : 0);
        var (saved, errors) = await Webhooks.SaveAsync(Git, Actor, Repo, Id, new WebhookInput(Address, Secret, ClearSecret, events, IsActive), HttpContext.RequestAborted);
        if (saved is null)
        {
            // the events are one group of check boxes: their message stands at the first of them; the address is the field Address of the form
            AddErrors(errors.Select(e => e.Field switch
            {
                nameof(WebhookInput.Events) => e with { Field = nameof(Push) },
                nameof(WebhookInput.Url) => e with { Field = nameof(Address) },
                _ => e,
            }));
            return Page();
        }

        Flash(Text.T(IsNew ? "Common.CreatedNamed" : "Common.SavedNamed", Webhooks.Address(Address.Trim())));
        return LocalRedirect($"{Repo.Url}/settings/hooks/edit?id={saved}");
    }

    public async Task<IActionResult> OnPostTestAsync()
    {
        if (Id is not { } id || await Webhooks.TestAsync(Git, Actor, Repo, id, HttpContext.RequestAborted) is null)
        {
            return NotFound();
        }

        Flash(Text.T("Webhooks.TestSent"));
        return LocalRedirect($"{Repo.Url}/settings/hooks/edit?id={id}#deliveries");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (Id is not { } id || !await Webhooks.DeleteAsync(Git, Actor, Repo, id, HttpContext.RequestAborted))
        {
            return NotFound();
        }

        Flash(Text.T("Common.DeletedNamed", Webhooks.Address(Existing?.Url ?? string.Empty)));
        return LocalRedirect($"{Repo.Url}/settings/hooks");
    }
}
