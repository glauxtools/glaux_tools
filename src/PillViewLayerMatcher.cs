using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Buraqueira_Tools
{
    /// <summary>
    /// Motor puro de correspondência entre nomes de vista ativa (ex.: 'Model_Top', 'Teatro_Isometric_NE', 'Right', 'Planta')
    /// e regras de visibilidade de uma pilha Pill View Layer (aceita listas, vírgulas, aliases EN/PT, wildcards '*'/'All' e negação '!Top').
    /// </summary>
    public static class PillViewLayerMatcher
    {
        public static bool Matches(string activeViewName, IReadOnlyList<string> rawRules, out string matchedRule)
        {
            matchedRule = "";
            var posRules = new List<string>();
            var negRules = new List<string>();

            if (rawRules != null)
            {
                for (int i = 0; i < rawRules.Count; i++)
                {
                    string raw = rawRules[i];
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var parts = raw.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var p in parts)
                    {
                        string t = p.Trim();
                        if (string.IsNullOrEmpty(t)) continue;
                        if (t.StartsWith("!") && t.Length > 1)
                            negRules.Add(t.Substring(1).Trim());
                        else
                            posRules.Add(t);
                    }
                }
            }

            // Sem regras = sempre visível
            if (posRules.Count == 0 && negRules.Count == 0)
            {
                matchedRule = "All";
                return true;
            }

            string normActive = Normalize(activeViewName);
            if (string.IsNullOrEmpty(normActive))
                return false;

            string activeCanon = ResolveCanonicalView(normActive);

            // 1. Qualquer regra negativa que bater exclui a vista
            foreach (var nr in negRules)
            {
                if (SingleRuleMatches(normActive, activeCanon, nr))
                    return false;
            }

            // 2. Se só havia regras negativas (ex.: "!Top"), tudo que não bateu nas negativas fica visível
            if (posRules.Count == 0)
            {
                matchedRule = "!" + string.Join(", !", negRules);
                return true;
            }

            // 3. Caso contrário, precisa bater em pelo menos uma regra positiva
            foreach (var pr in posRules)
            {
                if (SingleRuleMatches(normActive, activeCanon, pr))
                {
                    matchedRule = pr;
                    return true;
                }
            }

            return false;
        }

        private static bool SingleRuleMatches(string normActive, string activeCanon, string rawRule)
        {
            string normRule = Normalize(rawRule);
            if (string.IsNullOrEmpty(normRule)) return false;

            // Wildcards globais
            if (normRule == "*" || normRule == "all" || normRule == "todas" || normRule == "todos")
                return true;

            // Igualdade direta normalizada
            if (normActive == normRule)
                return true;

            // Grupos canônicos ('All Isometric' / 'Isometric', 'All Orthogonal' / 'Orthogonal')
            string compactRule = normRule.Replace(" ", "");
            if (compactRule == "allisometric" || compactRule == "alliso" || compactRule == "isometric" ||
                compactRule == "isometrics" || compactRule == "isometrica" || compactRule == "isometricas" ||
                compactRule == "iso" || compactRule == "axonometric")
            {
                return activeCanon.StartsWith("isometric_", StringComparison.Ordinal);
            }
            if (compactRule == "allorthogonal" || compactRule == "allortho" || compactRule == "orthogonal" ||
                compactRule == "ortogonal" || compactRule == "ortogonais" || compactRule == "elevations" ||
                compactRule == "fachadas")
            {
                return activeCanon == "top" || activeCanon == "bottom" ||
                       activeCanon == "front" || activeCanon == "back" ||
                       activeCanon == "left" || activeCanon == "right";
            }

            // Comparação por alias canônico (ex.: 'Top' <-> 'Model_Top' <-> 'Planta'; 'Iso NE' <-> 'Teatro_Isometric_NE')
            string ruleCanon = ResolveCanonicalView(normRule);
            if (!string.IsNullOrEmpty(ruleCanon) && !string.IsNullOrEmpty(activeCanon) && ruleCanon == activeCanon)
                return true;

            // Match por tokens inteiros (ex.: regra 'Corte AA' bate com 'Teatro_Corte_AA', mas 'Top' não bate com 'Stop')
            if (ContainsWholeTokens(normActive, normRule))
                return true;

            return false;
        }

        internal static string ResolveCanonicalView(string normText)
        {
            if (string.IsNullOrEmpty(normText)) return "";
            string compact = normText.Replace(" ", "");

            // Isométricas específicas primeiro (NE, NW, SE, SW)
            if (HasTokenPair(normText, "isometric", "ne") || HasTokenPair(normText, "iso", "ne") ||
                HasTokenPair(normText, "isometrica", "ne") || HasTokenPair(normText, "axo", "ne") ||
                compact == "isone" || compact == "ne" || HasToken(normText, "nordeste"))
                return "isometric_ne";

            if (HasTokenPair(normText, "isometric", "nw") || HasTokenPair(normText, "iso", "nw") ||
                HasTokenPair(normText, "isometrica", "nw") || HasTokenPair(normText, "axo", "nw") ||
                compact == "isonw" || compact == "nw" || HasToken(normText, "noroeste"))
                return "isometric_nw";

            if (HasTokenPair(normText, "isometric", "se") || HasTokenPair(normText, "iso", "se") ||
                HasTokenPair(normText, "isometrica", "se") || HasTokenPair(normText, "axo", "se") ||
                compact == "isose" || compact == "se" || HasToken(normText, "sudeste"))
                return "isometric_se";

            if (HasTokenPair(normText, "isometric", "sw") || HasTokenPair(normText, "iso", "sw") ||
                HasTokenPair(normText, "isometrica", "sw") || HasTokenPair(normText, "axo", "sw") ||
                compact == "isosw" || compact == "sw" || HasToken(normText, "sudoeste"))
                return "isometric_sw";

            if (HasToken(normText, "perspective") || HasToken(normText, "perspectiva") || HasToken(normText, "persp"))
                return "perspective";

            if (HasToken(normText, "top") || HasToken(normText, "topo") || HasToken(normText, "planta") || HasToken(normText, "superior"))
                return "top";

            if (HasToken(normText, "bottom") || HasToken(normText, "inferior"))
                return "bottom";

            if (HasToken(normText, "front") || HasToken(normText, "frente") || HasToken(normText, "frontal"))
                return "front";

            if (HasToken(normText, "back") || HasToken(normText, "posterior") || HasToken(normText, "fundo") || HasToken(normText, "traseira"))
                return "back";

            if (HasToken(normText, "right") || HasToken(normText, "direita"))
                return "right";

            if (HasToken(normText, "left") || HasToken(normText, "esquerda"))
                return "left";

            return "";
        }

        private static bool HasToken(string norm, string token)
        {
            var tokens = norm.Split(' ');
            for (int i = 0; i < tokens.Length; i++)
                if (tokens[i] == token) return true;
            return false;
        }

        private static bool HasTokenPair(string norm, string a, string b)
        {
            var tokens = norm.Split(' ');
            bool hasA = false, hasB = false;
            for (int i = 0; i < tokens.Length; i++)
            {
                if (tokens[i] == a) hasA = true;
                if (tokens[i] == b) hasB = true;
            }
            return hasA && hasB;
        }

        private static bool ContainsWholeTokens(string haystack, string needle)
        {
            var h = haystack.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var n = needle.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (n.Length == 0 || n.Length > h.Length) return false;
            for (int i = 0; i <= h.Length - n.Length; i++)
            {
                bool ok = true;
                for (int j = 0; j < n.Length; j++)
                {
                    if (h[i + j] != n[j]) { ok = false; break; }
                }
                if (ok) return true;
            }
            return false;
        }

        internal static string Normalize(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string formD = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(formD.Length);
            bool lastSpace = false;
            for (int i = 0; i < formD.Length; i++)
            {
                char ch = formD[i];
                var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
                if (cat == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsLetterOrDigit(ch) || ch == '*')
                {
                    sb.Append(ch);
                    lastSpace = false;
                }
                else
                {
                    if (!lastSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        lastSpace = true;
                    }
                }
            }
            return sb.ToString().Trim();
        }
    }
}
