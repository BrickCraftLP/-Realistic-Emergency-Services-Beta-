using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace RealisticEMS
{
    /// <summary>Text language of the mod: Setting.Language, or the game's (Game).</summary>
    public enum ModLanguage { Game, English, German, French, Spanish, Russian }

    /// <summary>French and Spanish texts. Code keeps German/English pairs; Data/lang/fr.json and es.json map the English text
    /// to the translation (the UI imports the same files). A missing entry shows the English text.</summary>
    public static class I18n
    {
        private static readonly Dictionary<string, Dictionary<string, string>> s_Dicts = new Dictionary<string, Dictionary<string, string>>();

        /// <summary>"de", "en", "fr", "es" or "ru" for a game locale id ("fr-FR"), unless Setting.Language overrides it.</summary>
        public static string LangFor(string localeId)
        {
            switch (Mod.Setting?.Language)
            {
                case ModLanguage.English: return "en";
                case ModLanguage.German: return "de";
                case ModLanguage.French: return "fr";
                case ModLanguage.Spanish: return "es";
                case ModLanguage.Russian: return "ru";
            }
            var l = localeId != null && localeId.Length >= 2 ? localeId.Substring(0, 2) : "";
            return l == "de" || l == "fr" || l == "es" || l == "ru" ? l : "en";
        }

        public static string Tr(string lang, string de, string en)
        {
            if (lang == "de") return de;
            if (lang == "en" || en == null) return en;
            return Dict(lang).TryGetValue(en, out var s) ? s : en;
        }

        private static Dictionary<string, string> Dict(string lang)
        {
            if (s_Dicts.TryGetValue(lang, out var d)) return d;
            d = new Dictionary<string, string>();
            try
            {
                using var stream = typeof(I18n).Assembly.GetManifestResourceStream($"RealisticEMS.Data.lang.{lang}.json");
                if (stream != null)
                    using (var reader = new StreamReader(stream)) d = JsonConvert.DeserializeObject<Dictionary<string, string>>(reader.ReadToEnd()) ?? d;
            }
            catch (System.Exception e) { Log.Warn($"i18n: could not read {lang}.json: {e.Message}"); }
            return s_Dicts[lang] = d;
        }

        /// <summary>Both files parse and hold entries.</summary>
        public static void SelfCheck()
        {
            foreach (var l in new[] { "fr", "es" })
                if (Dict(l).Count == 0) Log.Warn($"i18n: {l}.json is empty or missing");
            if (Tr("de", "Ja", "Yes") != "Ja" || Tr("en", "Ja", "Yes") != "Yes" || Tr("fr", "x", "\u0001missing") != "\u0001missing") Log.Warn("i18n: self check failed");
        }
    }
}
