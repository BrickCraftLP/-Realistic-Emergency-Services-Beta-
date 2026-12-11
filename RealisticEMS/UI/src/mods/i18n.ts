// Mod language for the UI. Setting.cs registers RealisticEMS.Lang = "de" | "en" | "fr" | "es" | "ru" (Setting.Language, else the game's).
// Code keeps German/English pairs; French, Spanish and Russian come from Data/lang/*.json by the English text (shared with C#, I18n.cs).
import { useLocalization } from "cs2/l10n";
import FR from "../../../Data/lang/fr.json";
import ES from "../../../Data/lang/es.json";
import RU from "../../../Data/lang/ru.json";

export type Lang = "en" | "de" | "fr" | "es" | "ru";
const DICT: Record<"fr" | "es" | "ru", Record<string, string>> = { fr: FR, es: ES, ru: RU };

export const useLang = (): Lang => {
    const l = useLocalization().translate("RealisticEMS.Lang");
    return l === "de" || l === "fr" || l === "es" || l === "ru" ? l : "en";
};

/** fr/es given inline for texts with values in them; otherwise looked up, English when missing. */
export const tr = (lang: Lang, de: string, en: string, fr?: string, es?: string): string =>
    lang === "de" ? de : lang === "en" ? en : (lang === "fr" ? fr : lang === "es" ? es : undefined) ?? DICT[lang][en] ?? en;

/** Picks from a per-language table; tables without fr/es fall back to English. */
export const pick = <T,>(lang: Lang, table: { en: T; de: T; fr?: T; es?: T; ru?: T }): T => table[lang] ?? table.en;
