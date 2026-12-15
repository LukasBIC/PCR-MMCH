using Microsoft.AspNetCore.Html;

namespace PcrMmch.Web.Infrastructure;

/// <summary>Ikony z vizuálního prototypu (inline SVG, bez externích souborů).</summary>
public static class Icons
{
    private static readonly Dictionary<string, string> Paths = new()
    {
        ["video"] = """<rect x="2" y="4" width="16" height="13" rx="2"/><path d="m10 8 4 2.5-4 2.5V8Z"/><path d="m18 8 4-2v10l-4-2"/>""",
        ["dashboard"] = """<rect x="3" y="3" width="7" height="7" rx="1"/><rect x="14" y="3" width="7" height="7" rx="1"/><rect x="3" y="14" width="7" height="7" rx="1"/><rect x="14" y="14" width="7" height="7" rx="1"/>""",
        ["folder"] = """<path d="M3 7a2 2 0 0 1 2-2h5l2 2h7a2 2 0 0 1 2 2v10H3Z"/>""",
        ["plus"] = """<path d="M12 5v14M5 12h14"/>""",
        ["history"] = """<path d="M3 12a9 9 0 1 0 3-6.7L3 8"/><path d="M3 3v5h5M12 7v5l4 2"/>""",
        ["shield"] = """<path d="M12 2 4 6v6c0 5 3.5 8.5 8 10 4.5-1.5 8-5 8-10V6Z"/><path d="m9 12 2 2 4-4"/>""",
        ["audit"] = """<rect x="5" y="3" width="14" height="18" rx="2"/><path d="M9 8h6M9 12h6M9 16h4"/>""",
        ["calendar"] = """<rect x="3" y="5" width="18" height="16" rx="2"/><path d="M7 2v6M17 2v6M3 10h18"/>""",
        ["users"] = """<circle cx="9" cy="8" r="3"/><path d="M3 20v-2a6 6 0 0 1 12 0v2M16 5a3 3 0 0 1 0 6M17 14a5 5 0 0 1 4 5v1"/>""",
        ["gear"] = """<circle cx="12" cy="12" r="3"/><path d="M12 2v3m0 14v3M2 12h3m14 0h3M4.9 4.9 7 7m10 10 2.1 2.1M19.1 4.9 17 7M7 17l-2.1 2.1"/>""",
        ["search"] = """<circle cx="11" cy="11" r="7"/><path d="m16 16 5 5"/>""",
        ["download"] = """<path d="M12 3v13m-5-5 5 5 5-5M4 18v3h16v-3"/>""",
        ["file"] = """<path d="M6 2h8l5 5v15H6Z"/><path d="M14 2v5h5M9 13h7m-7 4h7"/>""",
        ["upload"] = """<path d="M12 16V3m-5 5 5-5 5 5M3 15v5h18v-5"/>""",
        ["check"] = """<path d="m4 12 5 5L20 6"/>""",
        ["lock"] = """<rect x="5" y="10" width="14" height="11" rx="2"/><path d="M8 10V7a4 4 0 0 1 8 0v3"/>""",
        ["play"] = """<circle cx="12" cy="12" r="10"/><path d="m10 8 6 4-6 4V8Z"/>""",
        ["mail"] = """<rect x="2" y="5" width="20" height="14" rx="2"/><path d="m3 7 9 7 9-7"/>""",
        ["help"] = """<circle cx="12" cy="12" r="10"/><path d="M9.1 9a3 3 0 0 1 5.8 1c0 2-3 3-3 3"/><path d="M12 17h.01"/>""",
        ["info"] = """<circle cx="12" cy="12" r="10"/><path d="M12 11v6M12 7h.01"/>""",
        ["arrow"] = """<path d="M5 12h14m-7-7 7 7-7 7"/>""",
        ["back"] = """<path d="M19 12H5m7-7-7 7 7 7"/>""",
        ["archive"] = """<rect x="3" y="5" width="18" height="16" rx="2"/><path d="M2 2h20v4H2zm8 9h4"/>""",
        ["harddrive"] = """<rect x="3" y="5" width="18" height="14" rx="2"/><circle cx="7" cy="14" r="1"/><path d="M11 14h7"/>""",
        ["refresh"] = """<path d="M21 6v6h-6M3 18v-6h6"/><path d="M4 10a8 8 0 0 1 14-4l3 6M3 12l3 6a8 8 0 0 0 14-4"/>""",
        ["bell"] = """<path d="M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9M10 21h4"/>""",
        ["warning"] = """<path d="m12 2 10 19H2Z"/><path d="M12 9v4m0 4h.01"/>""",
        ["link"] = """<path d="M10 13a5 5 0 0 0 8 1l2-2a5 5 0 0 0-7-7l-1 1M14 11a5 5 0 0 0-8-1l-2 2a5 5 0 0 0 7 7l1-1"/>""",
        ["logout"] = """<path d="M10 4H4v16h6m4-4 4-4-4-4m-7 4h11"/>""",
        ["print"] = """<path d="M6 9V2h12v7M6 18H4a2 2 0 0 1-2-2v-4a3 3 0 0 1 3-3h14a3 3 0 0 1 3 3v4a2 2 0 0 1-2 2h-2"/><path d="M6 15h12v7H6Z"/>""",
    };

    public static IHtmlContent Get(string name) =>
        new HtmlString("<svg viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.8\" " +
                       "stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\">" +
                       (Paths.TryGetValue(name, out var p) ? p : Paths["info"]) + "</svg>");
}
