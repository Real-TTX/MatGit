using System.Text.Json;
using MatGit.Localization;
using MatGit.Services.Hooks;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>
/// One delivery of a webhook (administrators of the repository): when it went where, the request (headers and the payload) and the answer (status, headers, the
/// start of the body) or why there was none; Send again (the same payload as a new delivery), Back.
/// </summary>
public sealed class WebhookDeliveryModel : RepoPageModel
{
    [BindProperty(SupportsGet = true)] public long Id { get; set; }

    public override string Tab => "settings";

    public DeliveryView Delivery { get; private set; } = null!;

    /// <summary>The payload, indented for reading.</summary>
    public string Payload { get; private set; } = string.Empty;

    protected override async Task<IActionResult?> LoadAsync()
    {
        if (await Webhooks.DeliveryAsync(Git, Repo, Id, HttpContext.RequestAborted) is not { } delivery)
        {
            return NotFound();
        }

        Delivery = delivery;
        try
        {
            using var json = JsonDocument.Parse(delivery.RequestBody);
            Payload = JsonSerializer.Serialize(json.RootElement, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (JsonException)
        {
            Payload = delivery.RequestBody;
        }

        return null;
    }

    /// <summary>The reason of a delivery without an answer, in words.</summary>
    public string? ErrorText => Delivery.Error switch
    {
        null => null,
        "timeout" => Text.T("Webhooks.Error.Timeout", (int)WebhookQueue.Timeout.TotalSeconds),
        "local-network" => Text.T("Webhooks.Error.Local"),
        "interrupted" => Text.T("Webhooks.Error.Interrupted"),
        "expired" => Text.T("Webhooks.Error.Expired"),
        var other => other,
    };

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await Webhooks.RedeliverAsync(Git, Actor, Repo, Id, HttpContext.RequestAborted) is not { } id)
        {
            return NotFound();
        }

        Flash(Text.T("Webhooks.Redelivered"));
        return LocalRedirect($"{Repo.Url}/settings/hooks/delivery?id={id}");
    }
}
