import { computed, nextTick, onUnmounted, shallowRef, watch, type Ref } from 'vue';
import { focusCrop } from '../lib/api';
import { onAccessLost } from '../lib/session';

type Point = { x: number; y: number };
type Frame = { url: string; region: ReturnType<typeof cropGeometry>; point: Point };
const range = 10_000;
const limit = (value: number, min: number, max: number) => Math.min(max, Math.max(min, Math.round(value)));

function cropGeometry(response: Response) {
    const read = (name: string) => {
        const value = response.headers.get(name);
        return value !== null && /^\d+$/.test(value) ? Number(value) : NaN;
    };
    const width = read('X-Source-Width');
    const height = read('X-Source-Height');
    const left = read('X-Crop-Left');
    const top = read('X-Crop-Top');
    const side = Math.min(1024, width, height);
    if (![width, height, left, top].every(Number.isSafeInteger) || side <= 0 ||
        left + side > width || top + side > height) throw new Error('Invalid focus region');
    return { width, height, left, top, side };
}

function axisPosition(viewport: number, side: number, point: number) {
    if (viewport >= side) return (viewport - side) / 2;
    return Math.max(viewport - side, Math.min(0, viewport / 2 - point));
}

function framePosition(frame: Frame, width: number, height: number) {
    const { region, point } = frame;
    return {
        x: axisPosition(width, region.side, point.x * region.width / range - region.left),
        y: axisPosition(height, region.side, point.y * region.height / range - region.top),
    };
}

export const focusDirections = [
    { name: 'left', key: 'ArrowLeft', x: -1, y: 0 },
    { name: 'up', key: 'ArrowUp', x: 0, y: -1 },
    { name: 'down', key: 'ArrowDown', x: 0, y: 1 },
    { name: 'right', key: 'ArrowRight', x: 1, y: 0 },
] as const;

export function useFocusInspection(options: {
    captureId: Ref<string>;
    source: Ref<string | null | undefined>;
    open: Ref<boolean>;
    online: Ref<boolean>;
    surface: Ref<HTMLElement | undefined>;
    restoreFocus: () => void;
    recheck: (id: string) => void;
}) {
    const active = shallowRef(false);
    const displayed = shallowRef<Frame>();
    const candidate = shallowRef<Frame>();
    const frames = computed(() => [displayed.value, candidate.value].filter(frame => frame !== undefined));
    const status = shallowRef<'loading' | 'unavailable' | 'ready'>('loading');
    const dragOffset = shallowRef<Point>();
    let center: Point = { x: 5000, y: 5000 };
    let controller: AbortController | undefined;
    let delay: ReturnType<typeof setTimeout> | undefined;
    let drag: { id: number; x: number; y: number } | undefined;

    function cancel() {
        clearTimeout(delay);
        controller?.abort();
        controller = undefined;
        if (candidate.value) URL.revokeObjectURL(candidate.value.url);
        candidate.value = undefined;
    }

    function clearDisplayed() {
        if (displayed.value) URL.revokeObjectURL(displayed.value.url);
        displayed.value = undefined;
    }

    function close(restore = true) {
        if (!active.value) return;
        active.value = false;
        cancel();
        clearDisplayed();
        drag = undefined;
        dragOffset.value = undefined;
        if (restore) void nextTick(() => { if (options.open.value && !active.value) options.restoreFocus(); });
    }

    async function load(point = center) {
        const id = options.captureId.value;
        const source = options.source.value;
        if (!active.value || !id || !source || !options.online.value) return;
        cancel();
        center = { x: limit(point.x, 0, range), y: limit(point.y, 0, range) };
        const requestedPoint = center;
        status.value = 'loading';
        const request = controller = new AbortController();
        const { signal } = request;
        try {
            const { response, blob, recheck } = await focusCrop(id, source, requestedPoint, signal);
            signal.throwIfAborted();
            if (recheck || response.status === 401 || response.status === 403 || response.status === 404) {
                clearDisplayed();
                options.recheck(id);
            }
            if (!blob?.size) throw new Error('Focus detail unavailable');
            const next = cropGeometry(response);
            const frame = candidate.value = { url: URL.createObjectURL(blob), region: next, point: requestedPoint };
            await nextTick();
            signal.throwIfAborted();
            const image = options.surface.value!.querySelector<HTMLImageElement>('img[hidden]')!;
            await image.decode();
            signal.throwIfAborted();
            if (image.naturalWidth !== next.side || image.naturalHeight !== next.side) throw new Error('Invalid focus size');
            const previous = displayed.value;
            displayed.value = frame;
            candidate.value = undefined;
            status.value = 'ready';
            await nextTick();
            if (previous) URL.revokeObjectURL(previous.url);
        } catch {
            if (signal.aborted) return;
            cancel();
            status.value = 'unavailable';
        } finally {
            if (controller === request) controller = undefined;
        }
    }

    function start(point: Point) {
        if (active.value || !options.online.value || !options.source.value) return;
        active.value = true;
        void load(point);
    }

    function move(dx: number, dy: number) {
        const scale = window.devicePixelRatio || 1;
        const frame = displayed.value;
        const geometry = frame?.region;
        const width = options.surface.value?.clientWidth || window.innerWidth || 1;
        const height = options.surface.value?.clientHeight || window.innerHeight || 1;
        const viewportWidth = width * scale;
        const viewportHeight = height * scale;
        let current = center;
        if (frame && frame.point === center) {
            const position = framePosition(frame, viewportWidth, viewportHeight);
            current = {
                x: Math.round(range * (frame.region.left + viewportWidth / 2 - position.x) / frame.region.width),
                y: Math.round(range * (frame.region.top + viewportHeight / 2 - position.y) / frame.region.height),
            };
        }
        const shift = (value: number, delta: number, sourceSize: number | undefined, viewportSize: number) => {
            if (!sourceSize || !geometry) return limit(value + range * delta * scale / viewportSize, 0, range);
            const margin = range * Math.min(geometry.side, viewportSize) / (2 * sourceSize);
            return limit(value + range * delta * scale / sourceSize, Math.round(margin), range - Math.round(margin));
        };
        const x = shift(current.x, dx, geometry?.width, viewportWidth);
        const y = shift(current.y, dy, geometry?.height, viewportHeight);
        if (x === current.x && y === current.y) return;
        center = { x, y };
        cancel();
        status.value = 'loading';
        delay = setTimeout(() => { void load(); }, 160);
    }

    function step(x: number, y: number) {
        const { clientWidth = 0, clientHeight = 0 } = options.surface.value ?? {};
        const side = (displayed.value?.region.side ?? 300) / (window.devicePixelRatio || 1);
        move(x * Math.min(side, clientWidth || side) / 3, y * Math.min(side, clientHeight || side) / 3);
    }

    function pointerDown(event: PointerEvent) {
        if (drag || event.button !== 0) return;
        drag = { id: event.pointerId, x: event.clientX, y: event.clientY };
        (event.currentTarget as HTMLElement).setPointerCapture(event.pointerId);
    }

    function pointerEnd(event: PointerEvent) {
        if (drag?.id !== event.pointerId) return;
        const { x, y } = drag;
        drag = undefined;
        dragOffset.value = undefined;
        if (event.type === 'pointerup') move(x - event.clientX, y - event.clientY);
    }

    function pointerMove(event: PointerEvent) {
        if (drag?.id === event.pointerId)
            dragOffset.value = { x: event.clientX - drag.x, y: event.clientY - drag.y };
    }

    function frameStyle(frame: Frame, { width, height, dpr }: { width: number; height: number; dpr: number }) {
        const position = framePosition(frame, width * dpr, height * dpr);
        const size = frame.region.side / dpr + 'px';
        const snap = (pixels: number, offset = 0) => Math.round(pixels + offset * dpr) / dpr + 'px';
        return { width: size, height: size, left: snap(position.x, dragOffset.value?.x), top: snap(position.y, dragOffset.value?.y) };
    }

    watch([options.captureId, options.source], () => close(), { flush: 'sync' });
    watch(options.online, online => { if (!online) close(); }, { flush: 'sync' });
    watch(options.open, open => { if (!open) close(false); }, { flush: 'sync' });
    const unsubscribe = onAccessLost(() => close(false));
    onUnmounted(() => { close(false); unsubscribe(); });

    return { active, displayed, candidate, frames, status, frameStyle, start, close, load, step, pointerDown, pointerMove, pointerEnd };
}
