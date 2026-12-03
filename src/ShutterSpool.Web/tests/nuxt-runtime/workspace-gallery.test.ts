import { flushPromises } from '@vue/test-utils';
import { expect, test, vi } from 'vitest';
import { buttonIn, live, loseAccess, mountWorkspace, photo, refresh, sessionCreated, transport } from './workspace-mount';
import ApertureBackground from '../../app/components/ApertureBackground.vue';
import CurationControls from '../../app/components/CurationControls.vue';
import { allRefreshScopes } from '../../app/lib/reconcile';
import { workspaceAccess } from '../../app/lib/workspace-access';

function mockReadyPreviews() {
    vi.spyOn(document, 'hidden', 'get').mockReturnValue(false);
    vi.spyOn(HTMLImageElement.prototype, 'decode').mockResolvedValue();
    let urlId = 0;
    vi.spyOn(URL, 'createObjectURL').mockImplementation(() => `blob:synthetic-preview-${++urlId}`);
    const revoke = vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});
    vi.stubGlobal('IntersectionObserver', class {
        constructor(private notify: (entries: { isIntersecting: boolean }[]) => void) {}
        observe(element: HTMLElement) { if (element.classList.contains('preview')) this.notify([{ isIntersecting: true }]); }
        disconnect() {}
    });
    const etag = '"original"';
    const ready = new Response('synthetic preview', { headers: { 'X-Preview-State': 'ready', ETag: etag } });
    transport.derivative.mockResolvedValue({ response: ready, blob: new Blob(['synthetic preview']) });
    return { revoke, etag };
}

test('an idle safety refresh leaves ready thumbnails in the same grid tiles while revalidating them', async () => {
    const { revoke, etag } = mockReadyPreviews();
    const gridPage = { items: [photo('a'), photo('b')] };
    transport.page.mockResolvedValue(gridPage);
    const { view } = await mountWorkspace({ realPreviews: true });
    const visibleImages = () => view.findAll('.gallery-tile img:not([hidden])').map(img => img.element);
    const original = visibleImages();
    const originalUrls = original.map(img => img.getAttribute('src'));
    expect(original).toHaveLength(2);
    const page = Promise.withResolvers<typeof gridPage>();
    const revalidation = Promise.withResolvers<unknown>();
    transport.page.mockReturnValueOnce(page.promise);
    transport.derivative.mockClear().mockReturnValue(revalidation.promise);
    const refreshWork = refresh(undefined, allRefreshScopes, { ids: new Set(), all: true });
    await flushPromises();
    const pageStatus = view.get('.scroll-boundary').text();
    page.resolve(gridPage);
    await refreshWork;
    await flushPromises();
    expect(visibleImages().map((img, index) => img === original[index])).toEqual([true, true]);
    expect(transport.derivative.mock.calls.map(([id, profile, , requestETag]) => [id, profile, requestETag])).toEqual([
        ['a', 'thumbnail', etag],
        ['b', 'thumbnail', etag],
    ]);
    expect(pageStatus).toBe('');
    revalidation.resolve({ response: new Response(null, { status: 304 }) });
    await flushPromises();
    expect(visibleImages().map((img, index) => img === original[index])).toEqual([true, true]);
    expect(original.map(img => img.getAttribute('src'))).toEqual(originalUrls);
    expect(revoke).not.toHaveBeenCalled();
});

test('a grid metadata refresh clears a withdrawn JPEG while the capture and its other originals remain', async () => {
    const { revoke } = mockReadyPreviews();
    const withJpeg = (state: string) => {
        const row = photo('a');
        return { ...row, assets: [{ id: 'jpeg-a', variant: 'JPEG', isPrimary: true }],
            retention: { ...row.retention, availableOriginals: [...row.retention.availableOriginals, { assetId: 'jpeg-a', variant: 'JPEG', state }] } };
    };
    transport.page.mockResolvedValue({ items: [withJpeg('available'), photo('b')] });
    const { view, tiles } = await mountWorkspace({ realPreviews: true });
    const url = view.get('[data-id="a"] img').attributes('src');
    const neighbor = view.get('[data-id="b"] img').element;
    transport.page.mockResolvedValue({ items: [withJpeg('pendingRemoval'), photo('b')] });
    transport.derivative.mockClear();
    await refresh();
    await flushPromises();
    expect(tiles()).toEqual(['a', 'b']);
    expect(view.get('[data-id="a"]').text()).toContain('Preview unavailable');
    expect(view.find('[data-id="a"] img').exists()).toBe(false);
    expect(view.get('[data-id="b"] img').element === neighbor).toBe(true);
    expect(revoke).toHaveBeenCalledExactlyOnceWith(url);
    expect(transport.derivative).not.toHaveBeenCalled();
});

test('filtering a populated grid shows loading feedback while its previous tiles remain visible', async () => {
    const { click, view, tiles } = await mountWorkspace();
    const pending = Promise.withResolvers<unknown>();
    transport.page.mockReturnValueOnce(pending.promise);
    await click('Favorites only');
    expect(transport.page.mock.lastCall?.[0].queryParameters.favoritesOnly).toBe(true);
    expect(tiles()).toEqual(['a', 'b']);
    expect(view.get('.scroll-boundary').text()).toBe('Loading photographs…');
    pending.resolve({ items: [] });
    await flushPromises();
    expect(view.get('.scroll-boundary').text()).toBe('');
});

test('aperture receives the selected view after accepted workspace changes', async () => {
    const { view, nav } = await mountWorkspace();
    const lens = view.getComponent(ApertureBackground);
    expect(lens.props('view')).toBe('Gallery');
    await nav('Sources');
    expect(lens.props('view')).toBe('Sources');
    await nav('Gallery');
    expect(lens.props('view')).toBe('Gallery');
});

test('cancelled navigation leaves the mounted aperture on the current view', async () => {
    const { view, nav } = await mountWorkspace({ curation: true });
    await view.get('input[aria-label="Add tag"]').setValue('unfinished');
    vi.mocked(window.confirm).mockReturnValue(false);
    await nav('Sources');
    expect(view.getComponent(ApertureBackground).props('view')).toBe('Curation');
    expect(view.get<HTMLInputElement>('input[aria-label="Add tag"]').element.value).toBe('unfinished');
});

test('workspace departure protects unresolved edits and allows clean or confirmed navigation', async () => {
    const { view } = await mountWorkspace({ curation: true });
    const router = view.vm.$router;
    const original = router.currentRoute.value.fullPath;
    const target = { path: '/workspace-departure-test', query: router.currentRoute.value.query };
    const removeRoute = router.addRoute({ path: target.path, component: { render: () => null } });
    const input = view.get<HTMLInputElement>('input[aria-label="Add tag"]');
    const unload = () => window.dispatchEvent(new Event('beforeunload', { cancelable: true }));

    try {
        expect(unload()).toBe(true);
        await router.push(target);
        expect(router.currentRoute.value.path).toBe(target.path);
        expect(window.confirm).not.toHaveBeenCalled();
        await router.push(original);

        await input.setValue('unfinished draft');
        expect(unload()).toBe(false);
        vi.mocked(window.confirm).mockReturnValueOnce(false);
        await router.push(target);
        expect(router.currentRoute.value.fullPath).toBe(original);
        expect(input.element.value).toBe('unfinished draft');

        await input.setValue('');
        expect(unload()).toBe(true);
        await router.push(target);
        expect(router.currentRoute.value.path).toBe(target.path);
        expect(window.confirm).toHaveBeenCalledTimes(1);
        await router.push(original);

        await input.setValue('discard this draft');
        vi.mocked(window.confirm).mockReturnValueOnce(true);
        await router.push(target);
        expect(router.currentRoute.value.path).toBe(target.path);
        expect(window.confirm).toHaveBeenCalledTimes(2);
    } finally {
        await router.push(original);
        removeRoute();
    }
});

test('explicit Capture links retain the requested photo across path casing and Curation membership', async () => {
    for (const released of [false, true]) {
        transport.detail.mockImplementation(async id => photo(id, { curation: { revision: 1, rating: 0, releasedAt: released ? new Date() : null } }));
        const { view, full, dispose } = await mountWorkspace({ curation: true, captureId: 'requested' });
        expect(view.get('h1').text()).toBe('Gallery');
        expect(full()?.querySelector('authorized-preview-stub')?.getAttribute('captureid')).toBe('requested');
        expect(full()?.querySelector('authorized-preview-stub')?.getAttribute('name')).toBe('Photo requested');
        const router = view.vm.$router;
        await router.replace('/Captures/requested?view=photo');
        expect(router.currentRoute.value.name).toBe('captures-id');
        expect(router.currentRoute.value.path).toBe('/Captures/requested');
        expect(full()?.querySelector('authorized-preview-stub')?.getAttribute('captureid')).toBe('requested');
        dispose();
    }
});

test('Curator and Viewer refreshes avoid Source configuration, Viewer opens no autosave session or keyboard mutation', async () => {
    for (const role of ['Curator', 'Viewer'] as const) {
        transport.waiting.mockClear();
        sessionCreated.mockClear();
        const { view, shell, click, dispose } = await mountWorkspace({ role });
        expect(transport.sources).not.toHaveBeenCalled();
        expect(transport.waiting).toHaveBeenCalledTimes(role === 'Curator' ? 1 : 0);
        expect(shell.querySelector('.main-nav')?.textContent).not.toMatch(/Sources|Delivery/);
        if (role === 'Viewer') {
            expect(shell.querySelector('.main-nav')?.textContent).not.toContain('Curation');
            await click('Fullscreen photographs');
            const key = new KeyboardEvent('keydown', { key: 'r', bubbles: true, cancelable: true });
            document.dispatchEvent(key);
            expect(key.defaultPrevented).toBe(false);
            expect(view.findComponent(CurationControls).exists()).toBe(false);
            expect(transport.save).not.toHaveBeenCalled();
            expect(transport.batch).not.toHaveBeenCalled();
            expect(sessionCreated).not.toHaveBeenCalled();
        }
        dispose();
    }
});

test('Viewer rendered inspection hides Favorite, Collection moves, Trash and administrator actions', async () => {
    const { view, inspect } = await mountWorkspace({ role: 'Viewer' });
    await inspect('a');
    expect(view.get('.gallery-inspection').text()).toContain('Photo a');
    for (const name of ['favorite-control-stub', 'collection-move-stub', '.retention-action', 'capture-resume-action-stub', 'no-delivery-intent-action-stub', 'privacy-erasure-panel-stub', '[aria-label="Gallery views"]', '.photo-select-action']) {
        expect(view.find(name).exists(), name).toBe(false);
    }
});

test('Gallery bulk Trash confirms the selected originals and sends their reviewed revisions', async () => {
    const second = photo('b');
    second.retention.captureRevision = 8;
    transport.page.mockResolvedValue({ items: [photo('a'), second] });
    const { view, select, click, btn } = await mountWorkspace();
    await view.get('[data-id="a"] .photo-select-action').trigger('click');
    await select('b');
    vi.mocked(window.confirm).mockReturnValueOnce(false);
    await click('Move selected to Trash');
    expect(window.confirm).toHaveBeenLastCalledWith(expect.stringContaining('Move 2 selected photographs to Trash'));
    expect(transport.trash).not.toHaveBeenCalled();
    live.online.value = false;
    await flushPromises();
    expect(btn('Move selected to Trash').element.disabled).toBe(true);
    live.online.value = true;
    await flushPromises();
    await click('Move selected to Trash');
    expect(transport.trash.mock.calls).toEqual([['a', { expectedRevision: 7 }], ['b', { expectedRevision: 8 }]]);
    expect(view.text()).toContain('2 selected photographs moved to Trash.');
});

test('Gallery stops dispatching unsent Trash moves when the user leaves Photos', async () => {
    const pending = Promise.withResolvers<unknown>();
    transport.trash.mockReturnValueOnce(pending.promise);
    const { view, select, click, btn } = await mountWorkspace();
    await view.get('[data-id="a"] .photo-select-action').trigger('click');
    await select('b');
    await click('Move selected to Trash');
    expect(transport.trash.mock.calls).toEqual([['a', { expectedRevision: 7 }]]);
    await click('Trash');
    pending.resolve(undefined);
    await flushPromises();
    await click('Photos');
    expect(transport.trash.mock.calls).toEqual([['a', { expectedRevision: 7 }]]);
    expect(btn('Move selected to Trash').element.disabled).toBe(true);
    expect(btn('Refresh and verify').exists()).toBe(true);
});

test('Gallery removes a targeted trashed photograph from the selection even when the following page fails', async () => {
    const { view, tiles, select, btn } = await mountWorkspace();
    await view.get('[data-id="a"] .photo-select-action').trigger('click');
    await select('b');
    transport.detail.mockResolvedValueOnce(photo('a', { retention: { disposition: 'trash' } }));
    transport.page.mockRejectedValueOnce({ responseStatusCode: 503 });
    await refresh(['a']);
    expect(tiles()).toEqual(['b']);
    expect(view.get('.bulk-bar').text()).toContain('1 selected');
    expect(btn('Download selected').element.disabled).toBe(false);
    expect(btn('Move selected to Trash').element.disabled).toBe(false);
});

test('leaving the photo browser aborts its pending page transport and fences the late response', async () => {
    const { view, nav } = await mountWorkspace();
    const pending = Promise.withResolvers<unknown>();
    transport.page.mockReturnValueOnce(pending.promise);
    const active = refresh();
    await flushPromises();
    const signal = transport.page.mock.lastCall![0].options[0].signal;
    expect(signal.aborted).toBe(false);
    await nav('Sources');
    expect(signal.aborted).toBe(true);
    pending.resolve({ items: [photo('late')] });
    await active;
    expect(view.get('h1').text()).toBe('Sources');
    await nav('Gallery');
    expect(view.find('[data-id="late"]').exists()).toBe(false);
});

test('targeted reconciliation fences late success and failure after view, query, or workspace ownership changes', async () => {
    for (const change of ['view', 'query', 'dispose']) {
        const { view, nav, dispose } = await mountWorkspace();
        const pending = Promise.withResolvers<unknown>();
        transport.detail.mockReturnValueOnce(pending.promise);
        const before = transport.page.mock.calls.length;
        const active = refresh(['a']);
        await flushPromises();
        const signal = transport.detail.mock.lastCall![1].options[0].signal;
        expect(signal.aborted).toBe(false);
        if (change === 'view') await nav('Sources');
        if (change === 'query') await view.get('button[aria-label="Red"]').trigger('click');
        if (change === 'dispose') dispose();
        await flushPromises();
        expect(signal.aborted).toBe(true);
        if (change === 'query') pending.reject({ responseStatusCode: 503 });
        else pending.resolve(photo('a', { displayName: 'stale detail' }));
        await active;
        expect(transport.failure).not.toHaveBeenCalled();
        expect(transport.page).toHaveBeenCalledTimes(before + Number(change === 'query'));
        if (change !== 'dispose') expect(view.text()).not.toContain('stale detail');
        dispose();
    }
});

test('targeted reconciliation removes a missing capture before the next row finishes', async () => {
    const { tiles } = await mountWorkspace();
    const missing = Promise.withResolvers<unknown>();
    const next = Promise.withResolvers<unknown>();
    transport.detail.mockClear()
        .mockReturnValueOnce(missing.promise)
        .mockReturnValueOnce(next.promise);
    transport.page.mockResolvedValueOnce({ items: [photo('b')] });

    const active = refresh(['a', 'b']);
    await flushPromises();
    expect(transport.detail.mock.calls.map(([id]) => id)).toEqual(['a']);
    missing.reject({ responseStatusCode: 404 });
    await flushPromises();
    expect(transport.detail.mock.calls.map(([id]) => id)).toEqual(['a', 'b']);
    expect(tiles()).toEqual(['b']);
    next.resolve(photo('b'));
    await active;
    expect(tiles()).toEqual(['b']);
});

test('Viewer reconciliation closes access at its deadline and discards a late page', async () => {
    const { tiles } = await mountWorkspace({ role: 'Viewer' });
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const pending = Promise.withResolvers<unknown>();
    transport.page.mockReturnValueOnce(pending.promise);

    const active = refresh();
    await flushPromises();
    const signal = transport.page.mock.lastCall![0].options[0].signal;
    await vi.advanceTimersByTimeAsync(7_999);
    expect(signal.aborted).toBe(false);
    expect(workspaceAccess.value?.role).toBe('Viewer');
    expect(tiles()).toEqual(['a', 'b']);
    await vi.advanceTimersByTimeAsync(1);
    expect(signal.aborted).toBe(true);
    expect(workspaceAccess.value).toBeUndefined();
    expect(tiles()).toEqual([]);
    pending.resolve({ items: [photo('late')] });
    await active;
    expect(tiles()).toEqual([]);
});

test('Gallery reconciliation restores its visible scroll anchor and keeps the selected photograph', async () => {
    const older = photo('older', { acceptedAt: new Date('2026-10-12T10:00:00Z') });
    const oldest = photo('oldest', { acceptedAt: new Date('2026-10-12T09:59:00Z') });
    const newer = photo('newer', { acceptedAt: new Date('2026-10-12T10:01:00Z') });
    transport.page.mockResolvedValueOnce({ items: [older, oldest] });
    const { tiles, view } = await mountWorkspace();
    await view.get('button[aria-label="Select Photo older"]').trigger('click');
    const anchor = view.get('[data-id="older"]').element;
    vi.spyOn(anchor, 'getBoundingClientRect').mockImplementation(() => new DOMRect(0, tiles().indexOf('older') * 180, 100, 100));
    const scroll = vi.spyOn(window, 'scrollBy').mockImplementation(() => {});
    transport.page.mockResolvedValue({ items: [newer, older, oldest] });

    await refresh();

    expect(tiles()).toEqual(['newer', 'older', 'oldest']);
    expect(view.get<HTMLInputElement>('input[aria-label="Select Photo older"]').element.checked).toBe(true);
    expect(scroll).toHaveBeenCalledExactlyOnceWith(0, 180);
});

test('closing inspection or losing access fences a late Gallery detail response', async () => {
    for (const exit of ['close', 'access']) {
        const { view, inspect, dispose } = await mountWorkspace();
        const late = Promise.withResolvers<unknown>();
        transport.detail.mockReturnValueOnce(late.promise);
        await inspect('b');
        expect(view.get('.gallery-inspection').text()).toContain('Loading photograph');
        if (exit === 'access') loseAccess();
        else await view.get('.gallery-inspection .photo-actions button:last-child').trigger('click');
        await flushPromises();
        late.resolve(photo('b', { displayName: 'late private row' }));
        await flushPromises();
        expect(view.find('.gallery-inspection').exists()).toBe(false);
        expect(view.text()).not.toContain('late private row');
        dispose();
    }
});

test('Gallery Fullscreen is explicit, uses active or first loaded Capture, and stays disabled when empty', async () => {
    const { view, inspect, full, click } = await mountWorkspace();
    const router = view.vm.$router;
    const route = router.currentRoute;
    const replace = vi.spyOn(router, 'replace');
    expect(full()).toBeNull();
    await click('Fullscreen photographs');
    await replace.mock.results.at(-1)?.value;
    expect(full()?.querySelector('authorized-preview-stub')?.getAttribute('captureid')).toBe('a');
    expect(route.value.fullPath).toBe('/captures/a');
    await buttonIn(full()!, 'Close viewer').trigger('click');
    await flushPromises();
    await replace.mock.results.at(-1)?.value;
    expect(route.value.fullPath).toBe('/');
    await inspect('b');
    expect(full()).toBeNull();
    await click('Fullscreen photographs');
    await replace.mock.results.at(-1)?.value;
    expect(full()?.querySelector('authorized-preview-stub')?.getAttribute('captureid')).toBe('b');
    expect(route.value.fullPath).toBe('/captures/b');
    await buttonIn(full()!, 'Close viewer').trigger('click');
    transport.page.mockResolvedValue({ items: [] });
    await refresh();
    expect(view.get<HTMLButtonElement>('.gallery-fullscreen').element.disabled).toBe(true);
});

test('an erasure followed by another hint still clears the old tile during a targeted read', async () => {
    const { revoke } = mockReadyPreviews();
    transport.page.mockResolvedValue({ items: [photo('a'), photo('b'), photo('c')] });
    const { tiles, view } = await mountWorkspace({ realPreviews: true });
    const erased = view.get('[data-id="a"] img').attributes('src');
    const pending = Promise.withResolvers<unknown>();
    transport.detail.mockReturnValueOnce(pending.promise);
    const active = refresh(['b']);
    await flushPromises();
    expect(transport.detail.mock.lastCall?.[0]).toBe('b');
    live.activity.value = { captureId: 'a', changeKind: 'erasure', sequence: 1 };
    live.activity.value = { captureId: 'c', changeKind: 'delivery', sequence: 2 };
    expect(revoke).toHaveBeenCalledExactlyOnceWith(erased);
    await flushPromises();
    expect(tiles()).toEqual(['b', 'c']);
    const page = Promise.withResolvers<unknown>();
    transport.page.mockReturnValueOnce(page.promise);
    const updated = photo('b', { displayName: 'Updated middle photo' });
    pending.resolve(updated);
    await flushPromises();
    expect(tiles()).toEqual(['b', 'c']);
    expect(view.get('[data-id="b"] .tile-open').attributes('aria-label')).toContain('Updated middle photo');
    expect(view.get('[data-id="c"] .tile-open').attributes('aria-label')).toContain('Photo c');
    page.resolve({ items: [updated, photo('c')] });
    await active;
});
