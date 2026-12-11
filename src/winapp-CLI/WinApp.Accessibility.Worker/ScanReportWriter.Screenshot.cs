// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Net;
using System.Text;

namespace WinApp.Accessibility.Worker;

internal static partial class ScanReportWriter
{
    private static void AppendScreenshot(StringBuilder html, WindowScanReport report)
    {
        static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
        html.Append("<h2>Find controls in the window</h2>");
        if (report.Screenshot is not { } screenshot)
        {
            html.Append("<p>No screenshot was requested. To save visible window content locally, rerun with <code>--include-screenshot --output &lt;new-directory&gt;</code>. Screenshots may contain sensitive text; do not enable this on a sensitive window.</p>");
            return;
        }
        html.Append("<p class=\"notice\">Screenshot capture was explicitly enabled. The image contains visible window content and may contain sensitive text. It is embedded in the local JSON and HTML; no automatic redaction is applied. Review before sharing.</p>");
        if (screenshot.Png is null || screenshot.Status is not ("available" or "partial"))
        {
            html.Append("<p>Window screenshot unavailable: ").Append(WebUtility.HtmlEncode(screenshot.Error))
                .Append(". Existing diagnostic results are retained. The app was not activated or restored, and screen capture was not used as a fallback.</p>");
            return;
        }
        html.Append("<p>Window-only PrintWindow image, captured at ")
            .Append(WebUtility.HtmlEncode(screenshot.CapturedUtc?.ToString("O", CultureInfo.InvariantCulture)))
            .Append(". Numbered boxes identify controls mentioned below, not extra violations. Repeated engine findings for the same control share a number.</p>")
            .Append("<p>Control identities and bounds were compared before and after capture. This is not an atomic scan: animation, text, or content may still differ from the earlier engine results. Separate popup windows are not included.</p>")
            .Append("<svg xmlns=\"http://www.w3.org/2000/svg\" class=\"window-capture\" style=\"max-width:")
            .Append(screenshot.Width).Append("px\" role=\"img\" aria-labelledby=\"capture-title capture-description\" viewBox=\"0 0 ")
            .Append(screenshot.Width).Append(' ').Append(screenshot.Height).Append("\">")
            .Append("<title id=\"capture-title\">Selected application window with numbered diagnostic controls</title>")
            .Append("<desc id=\"capture-description\">").Append(screenshot.Markers.Count)
            .Append(" control locations are numbered. The matching diagnostic items follow the image.</desc>")
            .Append("<image width=\"").Append(screenshot.Width).Append("\" height=\"").Append(screenshot.Height)
            .Append("\" href=\"data:image/png;base64,").Append(Convert.ToBase64String(screenshot.Png)).Append("\"/>");
        foreach (var marker in screenshot.Markers)
        {
            var labelX = Math.Clamp(marker.X, 0, Math.Max(0, screenshot.Width - 48));
            var labelY = Math.Clamp(marker.Y >= 32 ? marker.Y - 32 : marker.Y, 0, Math.Max(0, screenshot.Height - 32));
            html.Append("<g id=\"marker-").Append(marker.Number).Append("\"><title>Marker ").Append(marker.Number)
                .Append(": Element ").Append(marker.ElementId).Append("</title>")
                .Append("<rect x=\"").Append(Number(marker.X)).Append("\" y=\"").Append(Number(marker.Y))
                .Append("\" width=\"").Append(Number(marker.Width)).Append("\" height=\"").Append(Number(marker.Height))
                .Append("\" fill=\"none\" stroke=\"#c40000\" stroke-width=\"3\"/>")
                .Append("<rect x=\"").Append(Number(labelX)).Append("\" y=\"").Append(Number(labelY))
                .Append("\" width=\"48\" height=\"32\" fill=\"#ffec80\" stroke=\"#171717\"/>")
                .Append("<text x=\"").Append(Number(labelX + 24)).Append("\" y=\"").Append(Number(labelY + 24))
                .Append("\" text-anchor=\"middle\" font-size=\"24\" font-weight=\"bold\" fill=\"#171717\">")
                .Append(marker.Number).Append("</text></g>");
        }
        html.Append("</svg>");
        if (screenshot.Markers.Count == 0)
        {
            html.Append("<p>No controls have a reliable numbered location. A picture without markers does not establish an accessibility pass.</p>");
        }
        var unmatched = report.Groups.SelectMany(group => group.Findings).Count(finding => finding.ElementId is null);
        if (unmatched > 0)
        {
            html.Append("<p>").Append(unmatched).Append(" raw engine failure occurrences have no unique metadata match and are not marked.</p>");
        }
        if (screenshot.UnplacedElements.Count > 0)
        {
            html.Append("<p>Some diagnostic controls could not be placed reliably; no box is guessed:</p><ul>");
            foreach (var omission in screenshot.UnplacedElements)
            {
                html.Append("<li>Element ").Append(omission.ElementId).Append(": ")
                    .Append(WebUtility.HtmlEncode(omission.Reason)).Append(".</li>");
            }
            html.Append("</ul>");
        }
    }
}
