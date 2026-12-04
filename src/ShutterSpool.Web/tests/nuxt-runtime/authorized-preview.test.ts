import assert from 'node:assert/strict';
import { flushPromises, mount } from '@vue/test-utils';
import { afterEach, test, vi } from 'vitest';
import AuthorizedPreview from '../../app/components/AuthorizedPreview.vue';
import { previewUpdateListeners, type PreviewUpdate } from '../../app/lib/reconcile';

const { derivative, accessLost } = vi.hoisted(() => ({
    derivative: vi.fn(),
    accessLost: new Set<() => void>(),
}));
vi.mock('../../app/lib/api', () => ({ derivative }));
vi.mock('../../app/lib/session', () => ({
    onAccessLost(callback: () => void) {
        accessLost.add(callback);
        return () => accessLost.delete(callback);
    },
}));

let cleanup: (() => void) | undefined;
afterEach(() => {
    cleanup?.();
    cleanup = undefined;
    derivative.mockReset();
    accessLost.clear();
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
});

async function preview(knownSource = true, bindSource = false) {
    const revoke = vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});
    const decode = vi.spyOn(HTMLImageElement.prototype, 'decode').mockResolvedValue();
    let objectId = 0;
    vi.spyOn(URL, 'createObjectURL').mockImplementation(() => `blob:synthetic-preview-${++objectId}`);
    vi.spyOn(document, 'hidden', 'get').mockReturnValue(false);
    vi.stubGlobal('IntersectionObserver', class {
        constructor(private notify: IntersectionObserverCallback) {}
        observe() { this.notify([{ isIntersecting: true } as IntersectionObserverEntry], this as unknown as IntersectionObserver); }
        disconnect() {}
    });
    const requests: Array<{
        captureId: string;
        profile: string;
        signal: AbortSignal;
        etag?: string;
        dimension?: number;
        resolve: (value: Response) => void;
        reject: (error: Error) => void;
    }> = [];
    derivative.mockImplementation((captureId, profile, signal, etag, dimension) => {
        const pending = Promise.withResolvers<Response>();
        requests.push({ captureId, profile, signal, etag, dimension, resolve: pending.resolve, reject: pending.reject });
        signal.addEventListener('abort', () => pending.reject(new DOMException('Aborted', 'AbortError')), { once: true });
        return pending.promise.then(response => ({ response, blob: response.ok ? new Blob(['synthetic preview']) : undefined }));
    });
    const listeners = new Set<(update: PreviewUpdate) => void>();
    const wrapper = mount(AuthorizedPreview, {
        props: { captureId: 'capture', profile: 'detail', name: 'Synthetic Capture', sourceId: knownSource ? 'jpeg' : undefined, bindSource, maximumDimension: 512 },
        global: { provide: { [previewUpdateListeners as symbol]: listeners } },
    });
    cleanup = () => wrapper.unmount();
    return {
        wrapper, requests, revoke, decode,
        image: () => wrapper.get('img:not([hidden])'),
        url: () => wrapper.element.querySelector('img:not([hidden])')?.getAttribute('src'),
        display: () => (wrapper.emitted<[string]>('display') ?? []).map(([state]) => state),
        clearAccess: () => { accessLost.forEach(callback => callback()); },
        update: (update: PreviewUpdate = {}) => listeners.forEach(receive => receive(update)),
        unmount: () => { cleanup?.(); cleanup = undefined; },
    };
}

function ready(etag?: string) {
    return new Response('synthetic preview', { headers: { 'X-Preview-State': 'ready', ...(etag ? { ETag: etag } : {}) } });
}

test('an unavailable derivative reports its state without showing the server SVG as a photograph', async () => {
    const view = await preview();
    view.requests[0]!.resolve(new Response('<svg/>', { headers: { 'X-Preview-State': 'unavailable', 'Content-Type': 'image/svg+xml' } }));
    await flushPromises();
    assert.match(view.wrapper.text(), /Preview unavailable/);
    assert.equal(view.wrapper.find('img').exists(), false);
});

test('a ready hint replaces an older pending read with a fresh authorized derivative request', async () => {
    const view = await preview();
    view.update({ ids: new Set(['other']) });
    assert.equal(view.requests.length, 1);
    view.update({ ids: new Set(['capture']) });
    assert.equal(view.requests.length, 2);
    assert.equal(view.requests[0]!.signal.aborted, true);
    assert.equal(view.requests[1]!.captureId, 'capture');
    assert.equal(view.requests[1]!.profile, 'detail');
    view.requests[1]!.resolve(ready('published'));
    await flushPromises();
    assert.equal(view.image().attributes('alt'), 'Synthetic Capture');
    const url = view.url()!;
    assert.match(url, /^blob:/);
    view.clearAccess();
    await flushPromises();
    assert.equal(view.url(), undefined);
    assert.deepEqual(view.revoke.mock.calls, [[url]]);
});

test('a failed revalidation and its subsequent 304 keep the visible image and readiness', async () => {
    const view = await preview();
    view.requests[0]!.resolve(ready('published'));
    await flushPromises();
    const cachedUrl = view.url();
    view.update();
    view.requests[1]!.reject(new TypeError('Network unavailable'));
    await flushPromises();
    assert.equal(view.wrapper.text(), '');
    assert.equal(view.url(), cachedUrl);
    view.update();
    assert.equal(view.requests[2]!.etag, 'published');
    view.requests[2]!.resolve(new Response(null, { status: 304 }));
    await flushPromises();
    assert.equal(view.image().attributes('alt'), 'Synthetic Capture');
    assert.equal(view.url(), cachedUrl);
    assert.deepEqual(view.display(), ['ready']);
});

test.each(['pending', 'unavailable'])('bound revalidation keeps the same overview when its rendition is %s', async state => {
    const view = await preview(true, true);
    view.requests[0]!.resolve(ready('published'));
    await flushPromises();
    const url = view.url();
    view.update();
    view.requests[1]!.resolve(new Response('<svg/>', { headers: { 'X-Preview-State': state } }));
    await flushPromises();
    assert.ok(url);
    assert.equal(view.url(), url);
    assert.deepEqual(view.display(), ['ready']);
    assert.deepEqual(view.revoke.mock.calls, []);
});

test.each(['network', 'server', 'decode', 'retry'] as const)('a %s failure preserves a displayed preview even when its source metadata is unknown', async failure => {
    const view = await preview(false);
    view.requests[0]!.resolve(ready('published'));
    await flushPromises();
    const cachedUrl = view.url();
    assert.ok(cachedUrl);
    view.update();
    switch (failure) {
        case 'network':
            view.requests[1]!.reject(new TypeError('Network unavailable'));
            break;
        case 'server':
            view.requests[1]!.resolve(new Response(null, { status: 503 }));
            break;
        case 'decode':
            view.decode.mockRejectedValueOnce(new Error('Invalid image'));
            view.requests[1]!.resolve(ready('broken'));
            break;
        case 'retry':
            view.requests[1]!.resolve(new Response('<svg/>', { headers: { 'X-Preview-State': 'retry' } }));
            break;
    }
    await flushPromises();
    assert.equal(view.url(), cachedUrl);
    assert.deepEqual(view.display(), ['ready']);

    view.update();
    assert.equal(view.requests[2]!.etag, 'published');
    view.requests[2]!.resolve(new Response(null, { status: 404 }));
    await flushPromises();
    assert.equal(view.url(), undefined);
    assert.ok(view.revoke.mock.calls.some(([url]) => url === cachedUrl));
    assert.match(view.wrapper.text(), /Preview unavailable/);
});

test('explicit invalidation clears both the displayed frame and a decoding candidate', async () => {
    const view = await preview();
    view.requests[0]!.resolve(ready('published'));
    await flushPromises();
    const cachedUrl = view.url()!;
    assert.match(cachedUrl, /^blob:/);
    const pending = Promise.withResolvers<void>();
    view.decode.mockReturnValueOnce(pending.promise);
    view.update();
    view.requests[1]!.resolve(ready('candidate'));
    await flushPromises();
    const staged = view.wrapper.get('img[hidden]').attributes('src');
    view.update({ ids: new Set(['capture']), discard: true });
    await flushPromises();
    assert.equal(view.url(), undefined);
    assert.deepEqual(view.revoke.mock.calls, [[staged], [cachedUrl]]);
    assert.equal(view.requests[1]!.signal.aborted, true);
    assert.equal(view.requests.length, 2);
    pending.resolve();
    await flushPromises();
    assert.equal(view.url(), undefined);
    assert.match(view.wrapper.text(), /Preview unavailable/);
});

test('a later workspace refresh does not reload an unmounted preview', async () => {
    const view = await preview();
    view.unmount();
    assert.equal(view.requests[0]!.signal.aborted, true);
    view.update();
    assert.equal(view.requests.length, 1);
});

test('a forbidden derivative reread clears previously authorized private bytes without relying on global sign-out', async () => {
    const view = await preview();
    view.requests[0]!.resolve(ready('previous'));
    await flushPromises();
    const cachedUrl = view.url()!;
    assert.match(cachedUrl, /^blob:/);
    view.update();
    assert.equal(view.requests[1]!.etag, 'previous');
    view.requests[1]!.resolve(new Response(null, { status: 403 }));
    await flushPromises();
    assert.equal(view.url(), undefined);
    assert.deepEqual(view.revoke.mock.calls, [[cachedUrl]]);
    view.update();
    assert.equal(view.requests[2]!.etag, undefined);
});

test('dimension replacement keeps the displayed derivative through loading and failure', async () => {
    const view = await preview();
    view.requests[0]!.resolve(ready('old'));
    await flushPromises();
    const previous = view.url();
    await view.wrapper.setProps({ maximumDimension: 1024 });
    assert.equal(view.url(), previous);
    assert.equal(view.requests[1]!.etag, undefined);
    assert.equal(view.requests[1]!.dimension, 1024);
    view.requests[1]!.reject(new TypeError('Offline'));
    await flushPromises();
    assert.equal(view.url(), previous);
    await view.wrapper.setProps({ maximumDimension: 2048 });
    view.requests[2]!.resolve(ready());
    await flushPromises();
    assert.notEqual(view.url(), previous);
    assert.equal(view.image().attributes('alt'), 'Synthetic Capture');
});

test('display readiness waits for decode and promotes the existing hidden element in place', async () => {
    const view = await preview();
    const initial = Promise.withResolvers<void>();
    view.decode.mockReturnValueOnce(initial.promise);
    view.requests[0]!.resolve(ready('published'));
    await flushPromises();
    assert.equal(view.url(), undefined);
    assert.deepEqual(view.display(), []);
    const initialImage = view.wrapper.get('img[hidden]').element;
    initial.resolve();
    await flushPromises();
    assert.equal(view.image().element, initialImage);

    const replacement = Promise.withResolvers<void>();
    view.decode.mockReturnValueOnce(replacement.promise);
    view.update();
    view.requests[1]!.resolve(ready('replacement'));
    await flushPromises();
    const staged = view.wrapper.get('img[hidden]').element;
    assert.equal(view.image().element, initialImage);
    assert.equal(view.revoke.mock.calls.length, 0);
    replacement.resolve();
    await flushPromises();
    assert.equal(view.image().element, staged);
    assert.equal(view.image().classes().includes('preview-arrival'), false);
    assert.deepEqual(view.display(), ['ready']);
    assert.deepEqual(view.revoke.mock.calls, [[initialImage.getAttribute('src')]]);
});

test('a failed candidate decode preserves the displayed frame, but a pending source response clears it', async () => {
    const view = await preview();
    view.requests[0]!.resolve(ready('previous'));
    await flushPromises();
    const cachedUrl = view.url();
    view.update();
    view.decode.mockRejectedValueOnce(new Error('Invalid image'));
    view.requests[1]!.resolve(ready('broken'));
    await flushPromises();
    assert.equal(view.url(), cachedUrl);
    assert.deepEqual(view.display(), ['ready']);
    assert.equal(view.wrapper.find('img[hidden]').exists(), false);

    view.update();
    assert.equal(view.requests[2]!.etag, 'previous');
    view.requests[2]!.resolve(new Response('<svg/>', { headers: { 'X-Preview-State': 'pending' } }));
    await flushPromises();
    assert.equal(view.wrapper.find('img').exists(), false);
    assert.match(view.wrapper.text(), /Preview pending/);
});

test('changing the primary JPEG clears the visible frame and forgets its validator', async () => {
    const view = await preview();
    view.requests[0]!.resolve(ready('previous'));
    await flushPromises();
    const cachedUrl = view.url();
    await view.wrapper.setProps({ sourceId: 'another-jpeg' });
    assert.equal(view.url(), undefined);
    assert.deepEqual(view.revoke.mock.calls, [[cachedUrl]]);
    assert.equal(view.requests[1]!.etag, undefined);
});
