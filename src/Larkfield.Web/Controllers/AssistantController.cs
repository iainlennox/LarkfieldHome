using Larkfield.Web.Assistant;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Larkfield.Web.Controllers;

[Authorize]
public class AssistantController(AssistantService assistant, ConversationStore conversations) : Controller
{
    [HttpGet("/assistant")]
    public IActionResult Index() { ViewBag.Available = assistant.Available; return View(conversations.For(User)); }

    [HttpPost("/assistant/ask")]
    public async Task<IActionResult> Ask(string? question)
    {
        if (!string.IsNullOrWhiteSpace(question)) await assistant.AskAsync(conversations.For(User), User, question.Trim()[..Math.Min(question.Trim().Length, 1000)]);
        return Redirect("/assistant#latest");
    }

    [HttpPost("/assistant/decide")]
    public async Task<IActionResult> Decide(string requestId, bool approved)
    {
        await assistant.DecideAsync(conversations.For(User), User, requestId, approved);
        return Redirect("/assistant#latest");
    }

    [HttpPost("/assistant/clear")]
    public IActionResult Clear() { conversations.Clear(User); return Redirect("/assistant"); }
}
