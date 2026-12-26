import { bindValue, useValue } from "cs2/api";

const settings$ = bindValue<{ name: string; value: number }[]>("realisticEMS", "settings", []);
/** Setting.WardPlanning: off hides the Wards and Skill tree pages. */
export const useWardsOn = () => !!useValue(settings$).find(x => x.name === "WardPlanning")?.value;

/** "Open ward planner" in the selected-hospital window: the tablet listens and shows that hospital's Wards page. */
export const wardsLink = { id: 0, listener: null as null | (() => void) };
export const openWards = (id: number) => { wardsLink.id = id; wardsLink.listener?.(); };
