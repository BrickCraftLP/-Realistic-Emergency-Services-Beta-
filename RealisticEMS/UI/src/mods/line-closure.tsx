import { bindValue, useValue } from "cs2/api";
import { getModule } from "cs2/modding";
import { ComponentType, useMemo } from "react";

// Vanilla line overview (canvas): the closed part of the line from C# BusClosureOverlaySystem.Diagram, "start,end;start,end" (0-1).
const closure$ = bindValue<string>("realisticEMS", "lineClosure", "");
const ITEMS = "game-ui/game/components/selected-info-panel/selected-info-sections/route-sections/line-visualizer-section/canvas-items.ts";
const TRACK = 8, PADDING = 20, DASH = 9; // rem; TRACK and PADDING are vanilla's LINE_VISUALIZER_* values

let firstStop: any = null;
let ranges: number[][] = [];

/** Keeps the closed parts for stripedStop; the new segments array makes vanilla redraw when they change. */
export const LineClosureCanvas = (Vanilla: ComponentType<any>) => (props: any) => {
    const closure = useValue(closure$);
    ranges = useMemo(() => closure.split(";").filter(Boolean).map(r => r.split(",").map(Number)), [closure]);
    firstStop = props.stops?.[0];
    const segments = useMemo(() => (props.segments ? [...props.segments] : props.segments), [props.segments, closure]);
    return <Vanilla {...props} segments={segments} />;
};

const band = (ctx: any, from: number, to: number, radius: number, height: number, scale: number, width: number, color: string) => {
    const at = getModule(ITEMS, "calculatePosition"), off = (TRACK / 2 + PADDING) * scale;
    const steps = Math.max(1, Math.ceil((to - from) * 200));
    ctx.beginPath();
    for (let i = 0; i <= steps; i++) {
        const p = at(radius, height, from + ((to - from) * i) / steps);
        if (i) ctx.lineTo(p.x + off, p.y + off); else ctx.moveTo(p.x + off, p.y + off);
    }
    ctx.lineWidth = width;
    ctx.strokeStyle = color;
    ctx.stroke();
};

/** Vanilla draws track, stops, vehicles: stripes go in before the first stop, so stops and vehicles stay on top. */
export const stripedStop = (drawStop: any) => (ctx: any, stop: any, ...rest: any[]) => {
    if (stop === firstStop && ranges.length) {
        const [, radius, height] = rest, scale = rest[7];
        const length = 2 * Math.PI * radius + 2 * (height - 2 * radius);
        ctx.save();
        for (const [from, to] of ranges) {
            band(ctx, from, to, radius, height, scale, (TRACK + 3) * scale, "rgb(255, 204, 0)");
            const n = Math.max(1, Math.round(((to - from) * length) / (2 * DASH * scale))), dash = (to - from) / (2 * n);
            for (let i = 0; i < n; i++) band(ctx, from + (2 * i + 0.5) * dash, from + (2 * i + 1.5) * dash, radius, height, scale, TRACK * scale, "rgb(13, 13, 13)");
        }
        ctx.restore();
    }
    return drawStop(ctx, stop, ...rest);
};
