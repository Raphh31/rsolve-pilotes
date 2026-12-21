using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using RsolvePilotes.Infra;
using RsolvePilotes.Models;

namespace RsolvePilotes.Services
{
    /// <summary>Rapport du PC (matériel + pilotes) en HTML et en texte.</summary>
    public static class ReportService
    {
        public static OperationResult Export(SystemInfo sys, List<InstalledDriver> drivers,
            IEnumerable<DriverUpdateItem> updates, IEnumerable<LinkCheckItem> checks)
        {
            try
            {
                var dir = AppPaths.DataDir("Rapports");
                var baseName = "Rapport_" + AppPaths.SafeFileName(sys.ComputerName) + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm");
                var html = Path.Combine(dir, baseName + ".html");
                var txt = Path.Combine(dir, baseName + ".txt");
                var upd = (updates ?? Enumerable.Empty<DriverUpdateItem>()).ToList();
                var chk = (checks ?? Enumerable.Empty<LinkCheckItem>()).ToList();

                File.WriteAllText(html, BuildHtml(sys, drivers, upd, chk), new UTF8Encoding(true));
                File.WriteAllText(txt, BuildText(sys, drivers, upd, chk), new UTF8Encoding(true));
                return OperationResult.Success("Rapport enregistré", html);
            }
            catch (Exception ex)
            {
                return OperationResult.Fail("Rapport impossible : " + ex.Message);
            }
        }

        static string E(string s) => WebUtility.HtmlEncode(s ?? "");

        static string BuildHtml(SystemInfo sys, List<InstalledDriver> drivers, List<DriverUpdateItem> updates, List<LinkCheckItem> checks)
        {
            var sb = new StringBuilder();
            sb.Append(@"<!DOCTYPE html><html lang=""fr""><head><meta charset=""utf-8""><title>Rapport Rsolve - ")
              .Append(E(sys.ComputerName)).Append(@"</title><style>
body{font-family:'Segoe UI',Inter,Arial,sans-serif;background:#F4F7FA;color:#0F2A44;margin:0;padding:32px}
.wrap{max-width:1000px;margin:0 auto}
header{display:flex;align-items:center;gap:14px;margin-bottom:24px}
.logo{width:44px;height:44px;border-radius:11px;background:#0F2A44;color:#fff;font-weight:700;font-size:24px;display:flex;align-items:center;justify-content:center}
h1{font-size:22px;margin:0} .sub{color:#5B7189;font-size:13px}
h2{font-size:16px;margin:28px 0 10px;border-bottom:2px solid #14B8A6;padding-bottom:6px}
.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(300px,1fr));gap:12px}
.card{background:#fff;border:1px solid #DCE4EC;border-radius:10px;padding:14px 16px}
.card h3{margin:0 0 8px;font-size:14px;color:#14B8A6}
.row{display:flex;justify-content:space-between;gap:12px;font-size:13px;padding:3px 0;border-bottom:1px solid #F0F3F6}
.row span:first-child{color:#5B7189}
table{width:100%;border-collapse:collapse;background:#fff;border-radius:10px;overflow:hidden;font-size:12.5px}
th{background:#0F2A44;color:#fff;text-align:left;padding:8px}
td{padding:6px 8px;border-bottom:1px solid #EEF2F6;vertical-align:top}
.b{display:inline-block;padding:1px 8px;border-radius:10px;font-size:11px;font-weight:600}
.whql{background:#D5F5EF;color:#085041}.win{background:#E8EEF3;color:#0F2A44}.sig{background:#FFF3D6;color:#7A5200}.uns{background:#FDE2E2;color:#8A1F1F}
.up{background:#FFF3D6;color:#7A5200}.ok{background:#D5F5EF;color:#085041}
footer{margin-top:32px;color:#8CA3BA;font-size:12px;text-align:center}
").Append(Rsolve.Core.ReportStyle.DarkScreenCss).Append(@"</style></head><body><div class=""wrap"">");

            sb.Append(@"<header><div class=""logo"">R</div><div><h1>Rapport du PC ").Append(E(sys.ComputerName))
              .Append(@"</h1><div class=""sub"">Généré par Rsolve Pilotes le ").Append(DateTime.Now.ToString("dd/MM/yyyy à HH:mm"))
              .Append("</div></div></header>");

            sb.Append("<h2>Matériel et système</h2><div class=\"grid\">");
            foreach (var section in SystemInfoService.ToSections(sys))
            {
                sb.Append("<div class=\"card\"><h3>").Append(E(section.Title)).Append("</h3>");
                foreach (var r in section.Rows)
                    sb.Append("<div class=\"row\"><span>").Append(E(r.Label)).Append("</span><span>").Append(E(r.Value)).Append("</span></div>");
                sb.Append("</div>");
            }
            sb.Append("</div>");

            if (checks.Count > 0)
            {
                sb.Append("<h2>Carte graphique, chipset, carte mère</h2><table><tr><th>Élément</th><th>Versions</th><th>État</th><th>Remarque</th></tr>");
                foreach (var c in checks)
                {
                    var cls = c.Status == CheckStatus.Update || c.Status == CheckStatus.Warning ? "up" : "ok";
                    sb.Append("<tr><td><b>").Append(E(c.Category)).Append("</b><br>").Append(E(c.Name)).Append("</td><td>")
                      .Append(E(c.VersionLine)).Append("</td><td><span class=\"b ").Append(cls).Append("\">").Append(E(c.StatusText))
                      .Append("</span></td><td>").Append(E(c.Note)).Append("</td></tr>");
                }
                sb.Append("</table>");
            }

            sb.Append("<h2>Mises à jour Windows Update (").Append(updates.Count).Append(")</h2>");
            if (updates.Count == 0) sb.Append("<p class=\"sub\">Aucune mise à jour de pilote proposée (ou analyse non lancée).</p>");
            else
            {
                sb.Append("<table><tr><th>Pilote</th><th>Versions</th><th>État</th></tr>");
                foreach (var u in updates)
                    sb.Append("<tr><td>").Append(E(u.DisplayName)).Append("<br><span class=\"sub\">").Append(E(u.SubLine))
                      .Append("</span></td><td>").Append(E(u.VersionLine)).Append("</td><td>").Append(E(u.Status)).Append("</td></tr>");
                sb.Append("</table>");
            }

            var visible = drivers.Where(d => !d.IsInbox).ToList();
            sb.Append("<h2>Pilotes installés hors Windows (").Append(visible.Count).Append(")</h2>");
            sb.Append("<table><tr><th>Périphérique</th><th>Type</th><th>Fournisseur</th><th>Version</th><th>Date</th><th>Signature</th></tr>");
            foreach (var d in visible)
            {
                var cls = d.Badge == BadgeKind.Whql ? "whql" : d.Badge == BadgeKind.Windows ? "win" : d.Badge == BadgeKind.Signed ? "sig" : "uns";
                sb.Append("<tr><td>").Append(E(d.DeviceName)).Append("</td><td>").Append(E(d.DeviceClass)).Append("</td><td>")
                  .Append(E(d.Provider)).Append("</td><td>").Append(E(d.Version)).Append("</td><td>").Append(E(d.DateText))
                  .Append("</td><td><span class=\"b ").Append(cls).Append("\">").Append(E(d.BadgeText)).Append("</span></td></tr>");
            }
            sb.Append("</table><footer>Rsolve · Votre informatique, résolue</footer></div></body></html>");
            return sb.ToString();
        }

        static string BuildText(SystemInfo sys, List<InstalledDriver> drivers, List<DriverUpdateItem> updates, List<LinkCheckItem> checks)
        {
            var sb = new StringBuilder();
            sb.AppendLine("RAPPORT RSOLVE PILOTES - " + sys.ComputerName + " - " + DateTime.Now.ToString("dd/MM/yyyy HH:mm"));
            sb.AppendLine(new string('=', 70));
            foreach (var section in SystemInfoService.ToSections(sys))
            {
                sb.AppendLine();
                sb.AppendLine("[" + section.Title + "]");
                foreach (var r in section.Rows) sb.AppendLine("  " + r.Label + " : " + r.Value);
            }
            if (checks.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("[Carte graphique, chipset, carte mère]");
                foreach (var c in checks)
                    sb.AppendLine("  " + c.Category + " - " + c.Name + " | " + c.VersionLine + " | " + c.StatusText);
            }
            sb.AppendLine();
            sb.AppendLine("[Mises à jour Windows Update : " + updates.Count + "]");
            foreach (var u in updates) sb.AppendLine("  " + u.DisplayName + " | " + u.VersionLine + " | " + u.Status);
            sb.AppendLine();
            sb.AppendLine("[Pilotes installés hors Windows]");
            foreach (var d in drivers.Where(d => !d.IsInbox))
                sb.AppendLine("  " + d.DeviceName + " | " + d.Provider + " | " + d.Version + " | " + d.DateText + " | " + d.BadgeText);
            return sb.ToString();
        }
    }
}
