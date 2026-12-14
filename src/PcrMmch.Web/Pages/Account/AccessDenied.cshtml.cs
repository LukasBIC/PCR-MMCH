using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Account;

public class AccessDeniedModel(AuditService audit) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }

    public async Task OnGetAsync()
    {
        if (User.Identity?.IsAuthenticated != true)
            return;
        // Zaznamenáme jen cestu (bez query stringu), délku omezíme.
        var path = ReturnUrl is not null && Url.IsLocalUrl(ReturnUrl) ? ReturnUrl.Split('?')[0] : null;
        if (path is { Length: > 200 }) path = path[..200];
        await audit.WriteAsync(AuditService.Actions.AccessDenied, target: path, success: false);
    }
}
