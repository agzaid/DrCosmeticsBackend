using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Chatbot;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Chatbot.Commands.SaveChatbotSettings;
using LumaBeauty.Application.UseCases.Chatbot.Commands.TestChatbotConnection;
using LumaBeauty.Application.UseCases.Chatbot.Queries.GetChatbotSettings;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// The shopping assistant: its switch, the provider and model it answers with, and a button that proves the choice works.
/// <para>
/// The page cannot see or change a provider's address or key — those are deployment secrets. It chooses among the providers
/// the deployment configured, so a mistake here can never send a key to an address somebody typed into a form. The limits
/// and the day's usage are shown beside the form for information; they are configuration too.
/// </para>
/// </summary>
[AdminNav("Assistant", "chat-dots", 300, Group = "Shopping assistant")]
public sealed class ChatbotSettingsController : AdminControllerBase
{
    private readonly IMediator _mediator;

    public ChatbotSettingsController(IMediator mediator) => _mediator = mediator;

    [HttpGet]
    public Task<IActionResult> Index(CancellationToken cancellationToken) => PageAsync(form: null, cancellationToken);

    [HttpPost]
    public async Task<IActionResult> Save([Bind(Prefix = "Form")] ChatbotSettingsFormModel form, CancellationToken cancellationToken)
    {
        if (ModelState.IsValid)
        {
            var saved = await _mediator.Send(
                new SaveChatbotSettingsCommand(form.ToWrite(), ActorId), cancellationToken);
            if (saved.IsSuccess)
            {
                Flash(
                    FlashLevel.Success,
                    saved.Value!.Enabled
                        ? $"The assistant is on, answering with \"{saved.Value.EffectiveProvider}\" ({saved.Value.EffectiveModel})."
                        : "The assistant is off. Customers no longer see the launcher.");
                return RedirectToAction(nameof(Index));
            }

            ModelState.AddAppError(saved.Error!);
        }

        return await PageAsync(form, cancellationToken);
    }

    /// <summary>
    /// One tiny tool-free request to the saved provider, so the key, the address and the model name are proved before a
    /// customer meets them. Nothing is saved; the answer becomes a notice on the page.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Test(CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new TestChatbotConnectionCommand(), cancellationToken);
        if (result.IsSuccess && result.Value!.Success)
        {
            Flash(FlashLevel.Success, "Test passed. " + result.Value.Message);
        }
        else if (result.IsSuccess)
        {
            Flash(FlashLevel.Error, "Test failed. " + result.Value!.Message);
        }
        else
        {
            Flash(FlashLevel.Error, result.Error!.Message);
        }

        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// The page, with the posted form when a refusal is being shown again. A failure to load leaves the page empty with the
    /// reason in the validation summary rather than a blank screen.
    /// </summary>
    private async Task<IActionResult> PageAsync(ChatbotSettingsFormModel? form, CancellationToken cancellationToken)
    {
        var page = await _mediator.Send(new GetChatbotSettingsQuery(), cancellationToken);
        if (!page.IsSuccess)
        {
            ModelState.AddAppError(page.Error!);
            return View("Index", (ChatbotSettingsPageModel?)null);
        }

        var loaded = page.Value!;
        return View("Index", new ChatbotSettingsPageModel(
            form ?? ChatbotSettingsFormModel.From(loaded.Settings),
            loaded.Settings,
            loaded.Providers,
            loaded.Limits,
            loaded.UsageToday));
    }
}
