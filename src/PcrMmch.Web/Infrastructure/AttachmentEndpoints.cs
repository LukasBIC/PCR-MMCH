using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Infrastructure;

public static class AttachmentEndpoints
{
    public static string UploadUrl(Guid caseId) => $"/Pcr/Cases/{caseId}/Attachments";

    /// <summary>
    /// POST /Pcr/Cases/{id}/Attachments?name=původní.mp4 – tělo požadavku je obsah souboru (application/octet-stream).
    /// Antiforgery token se posílá v hlavičce RequestVerificationToken, takže se tělo nečte jako formulář.
    /// </summary>
    public static IEndpointRouteBuilder MapAttachmentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/Pcr/Cases/{id:guid}/Attachments", async (Guid id, HttpContext ctx, IAntiforgery antiforgery, UploadService uploads) =>
        {
            try
            {
                await antiforgery.ValidateRequestAsync(ctx);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.Json(new { message = "Neplatný bezpečnostní token. Načtěte stránku znovu." }, statusCode: 400);
            }

            if (!string.Equals(ctx.Request.ContentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
                return Results.Json(new { message = "Soubor se odesílá jako application/octet-stream." }, statusCode: 415);

            // Výchozí limit těla (30 MB) zvednout jen pro tento endpoint, na limit souboru.
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = uploads.MaxFileBytes;

            var r = await uploads.UploadAsync(ctx.User, id, ctx.Request.Query["name"], ctx.Request.ContentLength, ctx.Request.Body, ctx.RequestAborted);
            return Results.Json(new { message = r.Message, attachmentId = r.AttachmentId }, statusCode: r.StatusCode);
        })
        .RequireAuthorization(Roles.Pcr)
        .DisableAntiforgery(); // ověřuje se ručně výše (bez čtení formuláře)

        return app;
    }
}
