const q = new URLSearchParams(location.search).get("lang"), lang = q === "de" || q === "fr" || q === "es" || q === "ru" ? q : "en";
export const useLocalization = () => ({ translate: (k: string) => (k === "RealisticEMS.Lang" ? lang : k) });
