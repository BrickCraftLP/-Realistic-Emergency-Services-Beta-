// Mod language for the UI. Setting.cs registers RealisticEMS.Lang = "de" | "en" | "fr" | "es" (Setting.Language, else the game's).
// Code keeps German/English pairs; French and Spanish come from Data/lang/*.json by the English text (shared with C#, I18n.cs).
import { useLocalization } from "cs2/l10n";
import FR from "../../../Data/lang/fr.json";
import ES from "../../../Data/lang/es.json";

export type Lang = "en" | "de" | "fr" | "es";
const DICT: Record<"fr" | "es", Record<string, string>> = { fr: FR, es: ES };

export const useLang = (): Lang => {
    const l = useLocalization().translate("RealisticEMS.Lang");
    return l === "de" || l === "fr" || l === "es" ? l : "en";
};

/** fr/es given inline for texts with values in them; otherwise looked up, English when missing. */
export const tr = (lang: Lang, de: string, en: string, fr?: string, es?: string): string =>
    lang === "de" ? de : lang === "en" ? en : (lang === "fr" ? fr : es) ?? DICT[lang][en] ?? en;

/** Picks from a per-language table; tables without fr/es fall back to English. */
export const pick = <T,>(lang: Lang, table: { en: T; de: T; fr?: T; es?: T }): T => table[lang] ?? table.en;
