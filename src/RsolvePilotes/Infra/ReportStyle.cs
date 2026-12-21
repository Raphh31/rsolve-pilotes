using System;
using System.IO;
using System.Reflection;

namespace Rsolve.Core
{
    /// <summary>
    /// Habillage commun des rapports HTML : sombres à l'écran comme l'appli, blancs à l'impression
    /// (et en PDF via « Imprimer »), pour rester lisibles sur papier et économiser l'encre.
    /// Chaque rapport garde son style clair de base ; ce bloc ne fait que le recouvrir à l'écran.
    /// </summary>
    public static class ReportStyle
    {
        /// <summary>À ajouter juste avant &lt;/style&gt;.</summary>
        public const string DarkScreenCss = @"
@media screen{
body{background:#0A1A2B!important;color:#E8EEF3!important}
.card,.kpi,.m{background:#10243A!important;border-color:#22405F!important}
table{background:transparent!important}
.sub,.m span,.note,.kpi .l,.row span:first-child,footer{color:#8CA3BA!important}
th{background:#163050!important;color:#C9D6E2!important}
td,th,.row,ul.v li{border-color:#22405F!important}
tr.alert td{background:#3A3220!important}
.good,.ok,.whql{background:#0F3B36!important;color:#5EEAD4!important}
.caution,.up,.sig{background:#3D3218!important;color:#F2B84B!important}
.bad,.uns{background:#45222A!important;color:#F59A9A!important}
.unk,.info,.win{background:#163050!important;color:#C9D6E2!important}
.logo{background:#14B8A6!important;color:#04342C!important}
a{color:#2DD4BF}
svg{background:#10243A!important}
svg text{fill:#8CA3BA}
svg text[fill='#0F2A44']{fill:#E8EEF3}
svg line[stroke='#E3EAF0']{stroke:#22405F}
svg line[stroke='#0F2A44'],svg path[stroke='#0F2A44']{stroke:#C9D6E2}
.logo-print{display:none!important}
}
@media print{.logo-screen{display:none!important}}
";

        /// <summary>Les deux versions du logo : claire pour l'impression, pour fond sombre à l'écran. "" si absent.</summary>
        public static string LogoTags()
        {
            var print = Embedded("Rsolve.logo-clair.png");
            var screen = Embedded("Rsolve.logo-sombre.png");
            if (print.Length == 0 && screen.Length == 0) return "";
            if (screen.Length == 0) return "<img src=\"" + print + "\" alt=\"Rsolve\">";
            if (print.Length == 0) return "<img src=\"" + screen + "\" alt=\"Rsolve\">";
            return "<img class=\"logo-print\" src=\"" + print + "\" alt=\"Rsolve\"><img class=\"logo-screen\" src=\"" + screen + "\" alt=\"Rsolve\">";
        }

        static string Embedded(string name)
        {
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                {
                    if (s == null) return "";
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
                    }
                }
            }
            catch { return ""; }
        }
    }
}
