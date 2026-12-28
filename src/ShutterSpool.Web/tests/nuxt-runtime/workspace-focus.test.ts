import { flushPromises } from '@vue/test-utils';
import { expect, test, vi } from 'vitest';
import { buttonIn, live, loseAccess, mountWorkspace, photo, refresh, transport } from './workspace-mount';

function jpegPhoto(id: string, previewAssetId = `jpeg-${id}`) {
    return photo(id, { previewAssetId });
}

function readyCrop(left = 1488, top = 2488) {
    return {
        response: new Response(null, { headers: {
            'X-Source-Width': '4000', 'X-Source-Height': '6000', 'X-Crop-Left': String(left), 'X-Crop-Top': String(top),
        } }),
        blob: new Blob(['synthetic crop'], { type: 'image/png' }),
    };
}

function viewport(width: number, height: number, dpr = 1) {
    vi.spyOn(window, 'innerWidth', 'get').mockReturnValue(width);
    vi.spyOn(window, 'innerHeight', 'get').mockReturnValue(height);
    vi.spyOn(window, 'devicePixelRatio', 'get').mockReturnValue(dpr);
}

function decodeImages(width = 1024, height = width) {
    vi.spyOn(HTMLImageElement.prototype, 'decode').mockResolvedValue();
    vi.spyOn(HTMLImageElement.prototype, 'naturalWidth', 'get').mockReturnValue(width);
    vi.spyOn(HTMLImageElement.prototype, 'naturalHeight', 'get').mockReturnValue(height);
    let url = 0;
    vi.spyOn(URL, 'createObjectURL').mockImplementation(() => `blob:synthetic-${++url}`);
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});
}

function readyOverview() {
    return { response: new Response(null, { headers: { 'X-Preview-State': 'ready' } }), blob: new Blob(['synthetic overview']) };
}

function visiblePreviews() {
    vi.spyOn(document, 'hidden', 'get').mockReturnValue(false);
    vi.stubGlobal('IntersectionObserver', class {
        constructor(private notify: (entries: { isIntersecting: boolean }[]) => void) {}
        observe(element: HTMLElement) { if (element.classList.contains('preview')) this.notify([{ isIntersecting: true }]); }
        disconnect() {}
    });
}

test('Curation enters at the framed point and returns to the same overview and draft', async () => {
    transport.detail.mockImplementation(async id => jpegPhoto(id));
    transport.focusCrop.mockResolvedValue({ response: new Response(null, { status: 503 }) });
    const w = await mountWorkspace({ role: 'Curator', curation: true });
    await w.nav('Curation');
    await w.view.get('input[aria-label="Add tag"]').setValue('working draft');
    await w.click('Fullscreen');
    const dialog = w.full()!;
    vi.spyOn(dialog, 'clientWidth', 'get').mockReturnValue(1000);
    vi.spyOn(dialog, 'clientHeight', 'get').mockReturnValue(800);
    const key = (key: string) => dialog.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }));
    await buttonIn(dialog, 'Zoom in').trigger('click');
    key('ArrowRight');
    await flushPromises();
    const preview = dialog.querySelector<HTMLElement>('authorized-preview-stub')!;
    const framed = preview.style.transform;
    await buttonIn(dialog, 'Inspect at 1:1').trigger('click');
    expect(transport.focusCrop).toHaveBeenCalledExactlyOnceWith('a', 'jpeg-a', { x: 5320, y: 5000 }, expect.any(AbortSignal));
    key('Escape');
    await flushPromises();
    expect(w.full()).toBe(dialog);
    expect(document.activeElement).toBe(buttonIn(dialog, 'Inspect at 1:1').element);
    expect(preview.style.transform).toBe(framed);
    expect(w.view.get<HTMLInputElement>('input[aria-label="Add tag"]').element.value).toBe('working draft');
});

test.each(['disconnect', 'photo change', 'source change', 'access loss', 'close viewer'] as const)(
    'direction changes and a drag coalesce, and a late replacement is discarded after %s',
    async exit => {
        transport.detail.mockImplementation(async id => jpegPhoto(id));
        const late = Promise.withResolvers<ReturnType<typeof readyCrop>>();
        transport.focusCrop.mockResolvedValueOnce(readyCrop()).mockReturnValueOnce(late.promise);
        vi.spyOn(window, 'devicePixelRatio', 'get').mockReturnValue(2);
        vi.spyOn(HTMLImageElement.prototype, 'decode').mockResolvedValue();
        vi.spyOn(HTMLImageElement.prototype, 'naturalWidth', 'get').mockReturnValue(1024);
        vi.spyOn(HTMLImageElement.prototype, 'naturalHeight', 'get').mockReturnValue(1024);
        const create = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:focus');
        const revoke = vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});
        const w = await mountWorkspace({ role: 'Viewer' });
        vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
        await w.click('Fullscreen photographs');
        const dialog = w.full()!;
        await buttonIn(dialog, 'Inspect at 1:1').trigger('click');
        await flushPromises();
        const surface = dialog.querySelector<HTMLElement>('.focus-surface')!;
        const displayed = surface.querySelector<HTMLImageElement>('img:not([hidden])')!;
        expect(displayed.style.width).toBe('512px');
        expect(displayed.getAttribute('src')).toBe('blob:focus');
        vi.spyOn(surface, 'clientWidth', 'get').mockReturnValue(840);
        vi.spyOn(surface, 'clientHeight', 'get').mockReturnValue(640);
        Object.defineProperty(surface, 'setPointerCapture', { value: vi.fn() });
        await buttonIn(dialog, 'Move focus down').trigger('click');
        const pointer = (type: string, x: number) => surface.dispatchEvent(
            new PointerEvent(type, { bubbles: true, pointerId: 1, clientX: x, clientY: 100, pointerType: 'touch' }),
        );
        pointer('pointerdown', 320);
        pointer('pointermove', 280);
        pointer('pointermove', 240);
        pointer('pointerup', 220);
        expect(transport.focusCrop).toHaveBeenCalledTimes(1);
        await vi.advanceTimersByTimeAsync(160);
        expect(transport.focusCrop).toHaveBeenCalledTimes(2);
        expect(transport.focusCrop.mock.lastCall?.[2]).toEqual({ x: 5500, y: 5569 });
        const signal = transport.focusCrop.mock.lastCall?.[3] as AbortSignal;
        if (exit === 'disconnect') live.online.value = false;
        if (exit === 'photo change') await buttonIn(dialog, 'Next photograph').trigger('click');
        if (exit === 'source change') {
            transport.detail.mockImplementation(async id => jpegPhoto(id, 'replacement-jpeg'));
            await refresh(['a']);
        }
        if (exit === 'access loss') loseAccess();
        if (exit === 'close viewer') await buttonIn(dialog, 'Close viewer').trigger('click');
        await flushPromises();
        expect(signal.aborted).toBe(true);
        expect(revoke).toHaveBeenCalledExactlyOnceWith('blob:focus');
        late.resolve(readyCrop());
        await flushPromises();
        expect(create).toHaveBeenCalledTimes(1);
        expect(document.querySelector('.focus-surface')).toBeNull();
        if (exit === 'disconnect') {
            expect(w.full()?.querySelector('authorized-preview-stub[captureid="a"]')).toBeTruthy();
            expect(document.activeElement).toBe(buttonIn(dialog, 'Inspect at 1:1').element);
        }
    },
);

test.each([
    ['left', 0, 2488, 0, 5000, 'left', '0px'],
    ['right', 2976, 2488, 10000, 5000, 'left', '-704px'],
    ['up', 1488, 0, 5000, 0, 'top', '0px'],
    ['down', 1488, 4976, 5000, 10000, 'top', '-704px'],
] as const)('native detail reaches the %s edge in a narrow viewport', async (direction, left, top, x, y, axis, offset) => {
    viewport(320, 320);
    decodeImages();
    transport.detail.mockImplementation(async id => jpegPhoto(id));
    transport.focusCrop.mockReturnValueOnce(new Promise(() => {})).mockResolvedValueOnce(readyCrop(left, top));
    const w = await mountWorkspace({ role: 'Viewer' });
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    await w.click('Fullscreen photographs');
    const dialog = w.full()!;
    await buttonIn(dialog, 'Inspect at 1:1').trigger('click');
    const move = buttonIn(dialog, `Move focus ${direction}`);
    await move.trigger('click');
    await move.trigger('click');
    await vi.advanceTimersByTimeAsync(160);
    await flushPromises();
    const image = dialog.querySelector<HTMLImageElement>('.focus-surface img:not([hidden])')!;
    expect(transport.focusCrop.mock.lastCall?.[2]).toEqual({ x, y });
    expect(image.style.width).toBe('1024px');
    expect(image.style[axis]).toBe(offset);
    await move.trigger('click');
    await vi.advanceTimersByTimeAsync(160);
    expect(transport.focusCrop).toHaveBeenCalledTimes(2);
});

test.each([403, 404])('crop denial %s immediately removes the old overview during stalled capture reconciliation', async status => {
    visiblePreviews();
    decodeImages();
    transport.detail.mockImplementation(async id => jpegPhoto(id));
    transport.derivative.mockImplementation(async (_id, _profile, _signal, _etag, _size, source) =>
        source ? readyOverview() : { response: new Response(null, { headers: { 'X-Preview-State': 'pending' } }) });
    transport.focusCrop.mockResolvedValue({ response: new Response(null, { status }) });
    const w = await mountWorkspace({ role: 'Viewer', realPreviews: true });
    await w.click('Fullscreen photographs');
    const dialog = w.full()!;
    const original = dialog.querySelector<HTMLImageElement>('.zoom-surface img')?.src;
    expect(original).toMatch(/^blob:/);
    const recheck = Promise.withResolvers<ReturnType<typeof jpegPhoto>>();
    transport.detail.mockReturnValue(recheck.promise);
    await buttonIn(dialog, 'Inspect at 1:1').trigger('click');
    await flushPromises();
    expect(dialog.querySelector('.zoom-surface img')).toBeNull();
    expect(buttonIn(dialog, 'Inspect at 1:1').element.disabled).toBe(true);
    recheck.resolve(jpegPhoto('a'));
    await flushPromises();
    const fresh = dialog.querySelector<HTMLImageElement>('.zoom-surface img')?.src;
    expect(fresh).toMatch(/^blob:/);
    expect(fresh).not.toBe(original);
});

test('an uncertain overview stays clear through reauthorization and retries just once until the user asks again', async () => {
    visiblePreviews();
    decodeImages();
    transport.detail.mockImplementation(async id => jpegPhoto(id));
    const uncertain = () => ({
        response: Response.json({ title: 'Preview access could not be verified', errorCode: 'preview-access-unverified' }, { status: 503 }),
        recheck: true,
    });
    const bound = vi.fn().mockResolvedValueOnce(readyOverview())
        .mockImplementationOnce(uncertain).mockImplementationOnce(uncertain).mockImplementation(readyOverview);
    transport.derivative.mockImplementation(async (_id, _profile, _signal, _etag, _size, source) =>
        source ? bound() : { response: new Response(null, { headers: { 'X-Preview-State': 'pending' } }) });
    const w = await mountWorkspace({ role: 'Viewer', realPreviews: true });
    await w.click('Fullscreen photographs');
    const dialog = w.full()!;
    expect(dialog.querySelector('.zoom-surface img')).toBeTruthy();
    const detail = Promise.withResolvers<ReturnType<typeof jpegPhoto>>();
    transport.detail.mockReturnValue(detail.promise);
    await refresh(undefined, ['previews'], { ids: new Set(['a']), all: false });
    await flushPromises();
    expect(bound).toHaveBeenCalledTimes(2);
    expect(dialog.querySelector('.zoom-surface img')).toBeNull();
    expect(buttonIn(dialog, 'Inspect at 1:1').element.disabled).toBe(true);
    detail.resolve(jpegPhoto('a'));
    await flushPromises();
    expect(bound).toHaveBeenCalledTimes(3);
    await refresh(undefined, ['capture', 'previews'], { ids: new Set(['a']), all: false });
    await flushPromises();
    expect(bound).toHaveBeenCalledTimes(3);
    expect(buttonIn(dialog, 'Inspect at 1:1').element.disabled).toBe(true);
    await buttonIn(dialog, 'Retry overview').trigger('click');
    await flushPromises();
    expect(bound).toHaveBeenCalledTimes(4);
    expect(dialog.querySelector('.zoom-surface img')).toBeTruthy();
    expect(buttonIn(dialog, 'Inspect at 1:1').element.disabled).toBe(false);
    expect(dialog.textContent).not.toContain('Retry overview');
});

test('a failed Curator access recheck keeps the overview fenced and lets the user retry', async () => {
    visiblePreviews();
    decodeImages();
    transport.detail.mockImplementation(async id => jpegPhoto(id));
    const bound = vi.fn(readyOverview);
    transport.derivative.mockImplementation(async (_id, _profile, _signal, _etag, _size, source) =>
        source ? bound() : { response: new Response(null, { headers: { 'X-Preview-State': 'pending' } }) });
    transport.focusCrop.mockResolvedValue({ response: new Response(null, { status: 404 }) });
    const w = await mountWorkspace({ role: 'Curator', realPreviews: true });
    await w.click('Fullscreen photographs');
    const dialog = w.full()!;
    const original = dialog.querySelector<HTMLImageElement>('.zoom-surface img')?.src;
    expect(original).toMatch(/^blob:/);
    transport.detail.mockRejectedValue({ responseStatusCode: 503, errorCode: 'DEPENDENCY_UNAVAILABLE' });
    await buttonIn(dialog, 'Inspect at 1:1').trigger('click');
    await flushPromises();
    expect(dialog.querySelector('.zoom-surface img')).toBeNull();
    expect(buttonIn(dialog, 'Inspect at 1:1').element.disabled).toBe(true);
    expect(bound).toHaveBeenCalledTimes(1);
    const retry = buttonIn(dialog, 'Retry overview');
    transport.detail.mockImplementation(async id => jpegPhoto(id));
    await retry.trigger('click');
    await flushPromises();
    const fresh = dialog.querySelector<HTMLImageElement>('.zoom-surface img')?.src;
    expect(fresh).toMatch(/^blob:/);
    expect(fresh).not.toBe(original);
    expect(bound).toHaveBeenCalledTimes(2);
    expect(buttonIn(dialog, 'Inspect at 1:1').element.disabled).toBe(false);
});

test('Retry preserves keyboard focus and uses the newly framed overview when a crop is unavailable', async () => {
    viewport(320, 640);
    transport.detail.mockImplementation(async id => jpegPhoto(id));
    const unavailable = () => ({ response: new Response(null, { status: 503 }) });
    transport.focusCrop.mockResolvedValueOnce(unavailable()).mockReturnValueOnce(new Promise(() => {}));
    const w = await mountWorkspace({ curation: true });
    await w.click('Fullscreen');
    const dialog = w.full()!;
    vi.spyOn(dialog, 'clientWidth', 'get').mockReturnValue(320);
    vi.spyOn(dialog, 'clientHeight', 'get').mockReturnValue(640);
    await buttonIn(dialog, 'Inspect at 1:1').trigger('click');
    await flushPromises();
    await buttonIn(dialog, 'Zoom in').trigger('click');
    dialog.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
    const retry = buttonIn(dialog, 'Retry focus detail');
    retry.element.focus();
    await retry.trigger('click');
    expect(document.activeElement).toBe(buttonIn(dialog, 'Back to overview').element);
    expect(transport.focusCrop.mock.lastCall?.[2]).toEqual({ x: 6000, y: 5000 });
});

test.each(['pending', 'unavailable'])('zoom decodes fit first and retains it when the sharper overview is %s', async state => {
    viewport(960, 720);
    visiblePreviews();
    decodeImages();
    transport.detail.mockImplementation(async id => jpegPhoto(id));
    const fit = Promise.withResolvers<ReturnType<typeof readyOverview>>();
    const bound: { dimension: number | undefined; signal: AbortSignal }[] = [];
    transport.derivative.mockImplementation(async (_id, _profile, signal, _etag, dimension, source) => {
        if (!source) return { response: new Response(null, { headers: { 'X-Preview-State': 'pending' } }) };
        bound.push({ dimension, signal });
        return bound.length === 1 ? fit.promise : { response: new Response(null, { headers: { 'X-Preview-State': state } }) };
    });
    const w = await mountWorkspace({ curation: true, realPreviews: true });
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    await w.click('Fullscreen');
    const dialog = w.full()!;
    vi.spyOn(dialog, 'clientWidth', 'get').mockReturnValue(960);
    vi.spyOn(dialog, 'clientHeight', 'get').mockReturnValue(720);
    await buttonIn(dialog, 'Zoom in').trigger('click');
    await buttonIn(dialog, 'Zoom in').trigger('click');
    await vi.advanceTimersByTimeAsync(160);
    expect(bound.map(read => read.dimension)).toEqual([undefined]);
    expect(bound[0]!.signal.aborted).toBe(false);
    fit.resolve(readyOverview());
    await flushPromises();
    const image = dialog.querySelector('.zoom-surface img');
    expect(image).toBeTruthy();
    await vi.advanceTimersByTimeAsync(160);
    expect(bound.map(read => read.dimension)).toEqual([undefined, 1152]);
    expect(dialog.querySelector('.zoom-surface img')).toBe(image);
});

test('a known RAW-only capture shows an unavailable overview and disables focus inspection', async () => {
    visiblePreviews();
    const w = await mountWorkspace({ role: 'Viewer', realPreviews: true });
    await w.click('Fullscreen photographs');
    const dialog = w.full()!;
    expect(dialog.querySelector('.zoom-surface')?.textContent).toContain('Preview unavailable');
    expect(buttonIn(dialog, 'Inspect at 1:1').element.disabled).toBe(true);
    expect(transport.focusCrop).not.toHaveBeenCalled();
});
