using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace RsolvePilotes.Infra
{
    /// <summary>Règles de signature et d'empreinte, communes à la Boîte à outils et à Rsolve Pilotes (sans dépendance Windows, testées).</summary>
    public static class SignatureRules
    {
        /// <summary>
        /// Vrai si le sujet d'un certificat (« CN=Microsoft Corporation, O=Microsoft Corporation, … ») désigne bien
        /// l'éditeur attendu : le nom commun (CN) ou l'organisation (O) doit COMMENCER par ce nom, suivi d'un
        /// séparateur. « Microsoft Windows » et « Microsoft Corporation » passent ; « NotMicrosoft » ou
        /// « Acme (ex-Microsoft) » non.
        /// </summary>
        public static bool SignerMatches(string subject, string publisher)
        {
            if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(publisher)) return false;
            foreach (var field in new[] { "CN", "O" })
            {
                var m = Regex.Match(subject, @"(?:^|,\s*)" + field + @"=(""[^""]*""|[^,]*)");
                if (!m.Success) continue;
                var value = m.Groups[1].Value.Trim().Trim('"').Trim();
                if (!value.StartsWith(publisher, StringComparison.OrdinalIgnoreCase)) continue;
                if (value.Length == publisher.Length) return true;
                var next = value[publisher.Length];
                if (next == ' ' || next == '(' || next == ',' || next == '.') return true;
            }
            return false;
        }

        /// <summary>Lit une empreinte SHA-256 publiée (« hash  nom.exe ») : 64 caractères hexadécimaux, sinon null.</summary>
        public static string ParseSha256(string text)
        {
            var first = (text ?? "").Trim().Split(new[] { ' ', '\t', '\r', '\n', '*' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            return Regex.IsMatch(first, "^[0-9a-fA-F]{64}$") ? first.ToLowerInvariant() : null;
        }
    }
}
