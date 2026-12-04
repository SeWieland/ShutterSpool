import assert from 'node:assert/strict';
import { useNuxtApp } from '#app';
import { flushPromises } from '@vue/test-utils';
import type { User } from 'oidc-client-ts';
import { afterEach, beforeEach, test, vi } from 'vitest';

let nuxt: ReturnType<typeof useNuxtApp>;
const workspaceId = '2f2ed010-2a51-468a-a38a-a2372fba8211';
const member = '00000000-0000-0000-0000-000000000003';
const sessionUser = { access_token: 'synthetic', expires_in: 300, expired: false } as User;
let originalUrl: string;

beforeEach(() => {
    nuxt = useNuxtApp();
    originalUrl = location.pathname + location.search + location.hash;
    history.replaceState(history.state, '', '/');
    vi.resetModules();
});

afterEach(() => {
    history.replaceState(history.state, '', originalUrl);
    vi.useRealTimers();
    vi.unstubAllGlobals();
});

function access(role: 'Owner' | 'Curator' | 'Viewer') {
    return Response.json({
        membershipId: member, role, revision: 4,
        capabilities: {
            canCurate: role !== 'Viewer', canAdminister: role === 'Owner', canManageMembers: role === 'Owner', canManageOwners: role === 'Owner',
        },
        viewerPolicy: { includeUnreleased: false, revision: 2 },
    });
}

async function client() {
    const auth = await import('../../app/lib/session');
    auth.session.value = sessionUser;
    const workspace = await import('../../app/lib/workspace-access');
    const scope = await import('../../app/lib/workspace-context');
    const transport = await import('../../app/lib/api');
    return { auth, workspace, scope, transport };
}

test.each([401, 403])('preview denial %s withdraws access when only the headers have arrived', async status => {
    const { auth, workspace, transport } = await client();
    vi.stubGlobal('fetch', vi.fn(async () => access('Owner')));
    assert.equal(await workspace.refreshWorkspaceAccess(), true);
    let body!: ReadableStreamDefaultController<Uint8Array>;
    const response = new Response(new ReadableStream({ start(controller) { body = controller; } }), { status });
    vi.stubGlobal('fetch', vi.fn(async () => response));
    const pending = transport.derivative('photo', 'thumbnail', new AbortController().signal);
    await flushPromises();
    try {
        assert.equal(workspace.workspaceAccess.value, undefined);
        assert.equal(auth.session.value, status === 401 ? null : sessionUser);
    } finally {
        if (!response.bodyUsed) body.close();
        await pending;
    }
});

test('focus and fullscreen overview request the same primary JPEG with Viewer authorization', async () => {
    const { workspace, scope, transport } = await client();
    assert.equal(scope.bindInitialWorkspace([{ id: workspaceId, name: 'Synthetic studio' }], false), true);
    const requests: Array<{ url: URL; init: RequestInit }> = [];
    vi.stubGlobal('fetch', vi.fn(async (url: string, init: RequestInit) => {
        const parsed = new URL(url, location.origin);
        if (parsed.pathname === '/management/access') return access('Viewer');
        requests.push({ url: parsed, init });
        if (parsed.pathname.endsWith('/focus')) return new Response('synthetic crop', { headers: { 'Content-Type': 'image/png' } });
        return new Response('synthetic overview', { headers: { 'Content-Type': 'image/webp' } });
    }));
    await workspace.refreshWorkspaceAccess();
    const signal = new AbortController().signal;
    await transport.derivative('photo', 'detail', signal, undefined, 960, member);
    const crop = await transport.focusCrop('photo', member, { x: 0, y: 6700 }, signal);
    assert.equal(await crop.blob?.text(), 'synthetic crop');
    assert.deepEqual(requests.map(({ url, init }) => [
        url.pathname, url.searchParams.get('sourceAssetId'),
        new Headers(init.headers).get('X-ShutterSpool-Workspace'), new Headers(init.headers).get('Authorization'),
    ]), [
        ['/media/previews/photo/detail', member, workspaceId, 'Bearer synthetic'],
        ['/media/previews/photo/focus', member, workspaceId, 'Bearer synthetic'],
    ]);
    assert.equal(requests[0]!.url.searchParams.get('maximumDimension'), '960');
    assert.equal(requests[1]!.url.searchParams.get('x'), '0');
    assert.equal(requests[1]!.url.searchParams.get('y'), '6700');
    assert.equal(requests[1]!.init.cache, 'no-store');
});

test('a focus render failure preserves access while a confirmed membership denial withdraws it', async () => {
    const { workspace, transport } = await client();
    const responses = [
        access('Viewer'),
        Response.json({ title: 'Preview unavailable', errorCode: 'DEPENDENCY_UNAVAILABLE' }, { status: 503 }),
        Response.json({ title: 'Preview access could not be verified', errorCode: 'preview-access-unverified' }, { status: 503 }),
        new Response(null, { status: 403, headers: { 'X-ShutterSpool-Access-Denial': 'membership-revoked' } }),
    ];
    vi.stubGlobal('fetch', vi.fn(async () => responses.shift()!));
    await workspace.refreshWorkspaceAccess();
    const signal = new AbortController().signal;
    const point = { x: 5000, y: 5000 };
    const renderFailure = await transport.focusCrop('photo', member, point, signal);
    assert.equal(renderFailure.response.status, 503);
    assert.equal(renderFailure.recheck, false);
    assert.equal(workspace.workspaceAccess.value?.role, 'Viewer');
    const uncertainPublication = await transport.focusCrop('photo', member, point, signal);
    assert.equal(uncertainPublication.response.status, 503);
    assert.equal(uncertainPublication.recheck, true);
    assert.equal(workspace.workspaceAccess.value?.role, 'Viewer');
    assert.equal((await transport.focusCrop('photo', member, point, signal)).response.status, 403);
    assert.equal(workspace.workspaceAccess.value, undefined);
    assert.equal(workspace.workspaceRevoked.value, true);
});

test('a bound overview reconciles visibility uncertainty and fails closed on an explicit authorization outage', async () => {
    const { workspace, transport } = await client();
    const responses = [
        access('Viewer'),
        Response.json({ title: 'Preview access could not be verified', errorCode: 'preview-access-unverified' }, { status: 503 }),
        Response.json({ title: 'A required service is unavailable', errorCode: 'DEPENDENCY_UNAVAILABLE' }, { status: 503 }),
        Response.json({ title: 'Workspace permission denied', errorCode: 'authorization-unavailable' }, { status: 503 }),
    ];
    vi.stubGlobal('fetch', vi.fn(async () => responses.shift()!));
    await workspace.refreshWorkspaceAccess();
    const signal = new AbortController().signal;
    const result = await transport.derivative('photo', 'detail', signal, undefined, 960, member);
    assert.equal(result.recheck, true);
    assert.equal(workspace.workspaceAccess.value?.role, 'Viewer');
    assert.equal((await transport.derivative('photo', 'detail', signal, undefined, 960, member)).recheck, undefined);
    assert.equal(workspace.workspaceAccess.value?.role, 'Viewer');
    await transport.derivative('photo', 'detail', signal, undefined, 960, member);
    assert.equal(workspace.workspaceAccess.value, undefined);
});

test.each([
    ['{"errorCode":"DEPENDENCY_UNAVAILABLE"}', true],
    ['{"errorCode":"authorization-unavailable"}', false],
    ['null', false],
    ['service unavailable', false],
] as const)('a preview 503 with %s preserves access only for a confirmed dependency failure', async (body, retain) => {
    const { workspace, transport } = await client();
    vi.stubGlobal('fetch', vi.fn(async () => access('Owner')));
    await workspace.refreshWorkspaceAccess();
    vi.stubGlobal('fetch', vi.fn(async () => new Response(body, { status: 503 })));
    await transport.derivative('photo', 'thumbnail', new AbortController().signal);
    assert.equal(!!workspace.workspaceAccess.value, retain);
});

test.each(['timeout', 'tile left viewport', 'new workspace generation'])('a stalled preview 503 is scoped to the access that received it on %s', async reason => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const { workspace, transport } = await client();
    vi.stubGlobal('fetch', vi.fn(async () => access('Owner')));
    await workspace.refreshWorkspaceAccess();
    vi.stubGlobal('fetch', vi.fn(async (_url: string, init: RequestInit) =>
        new Response(new ReadableStream({
            start(controller) {
                init.signal!.addEventListener('abort', () => controller.error(init.signal!.reason), { once: true });
            },
        }), { status: 503 })));
    const request = new AbortController();
    const pending = transport.derivative('photo', 'thumbnail', request.signal);
    await flushPromises();
    if (reason === 'timeout') {
        await vi.advanceTimersByTimeAsync(10_001);
        assert.equal((await pending).response.status, 503);
    } else {
        if (reason === 'new workspace generation') {
            workspace.discardWorkspacePrivateState();
            vi.stubGlobal('fetch', vi.fn(async () => access('Viewer')));
            await workspace.refreshWorkspaceAccess();
        }
        request.abort();
        await assert.rejects(pending, { name: 'AbortError' });
    }
    const expectedRole = reason === 'new workspace generation' ? 'Viewer' : reason === 'tile left viewport' ? 'Owner' : undefined;
    assert.equal(workspace.workspaceAccess.value?.role, expectedRole);
});

test('API transport distinguishes denied commands, revoked membership and expired authentication from response machine codes', async () => {
    const responses = [
        access('Owner'),
        Response.json({ errorCode: 'permission-denied' }, { status: 403 }),
        Response.json({ errorCode: 'membership-revoked' }, { status: 403 }),
        Response.json({}, { status: 401 }),
    ];
    const fetch = vi.fn(async () => responses.shift()!);
    vi.stubGlobal('fetch', fetch);
    const { auth, workspace, transport } = await client();
    assert.equal(await workspace.refreshWorkspaceAccess(), true);
    const generation = auth.accessGeneration();
    await assert.rejects(transport.api.management.captures.byId(member).curation.put({}));
    assert.equal(auth.accessGeneration(), generation);
    assert.equal(workspace.workspaceAccess.value?.role, 'Owner');
    assert.equal(auth.session.value, sessionUser);

    await assert.rejects(transport.api.management.access.get());
    assert.equal(workspace.workspaceAccess.value, undefined);
    assert.equal(workspace.workspaceRevoked.value, true);
    assert.equal(auth.session.value, sessionUser);

    await assert.rejects(transport.api.management.access.get());
    assert.equal(auth.session.value, null);
    assert.equal(workspace.workspaceRevoked.value, false);
    assert.equal(fetch.mock.calls.length, 4, 'denied command is not retried');
});

test('management and queued previews use the scope at dispatch while workspace discovery and offers stay unscoped', async () => {
    const requests: Array<{ path: string; workspace: string | null; bearer: string | null }> = [];
    const held = Array.from({ length: 4 }, () => Promise.withResolvers<Response>());
    vi.stubGlobal('fetch', vi.fn((url: string, { headers }: RequestInit) => {
        const path = new URL(url, location.origin).pathname;
        const request = new Headers(headers);
        requests.push({ path, workspace: request.get('X-ShutterSpool-Workspace'), bearer: request.get('Authorization') });
        if (path.startsWith('/media/previews/hold-')) return held[Number(path.split('-').at(-1)?.split('/')[0])]!.promise;
        if (path === '/management/access') return Promise.resolve(access('Owner'));
        if (path.startsWith('/media/previews/')) return Promise.resolve(new Response('synthetic'));
        return Promise.resolve(Response.json({ items: [], incomplete: false }));
    }));
    const { scope, transport } = await client();
    const signal = new AbortController().signal;
    const fillers = held.map((_, index) => transport.derivative(`hold-${index}`, 'thumbnail', signal));
    const preview = transport.derivative('capture', 'thumbnail', signal);
    const obsolete = new AbortController();
    const canceled = transport.derivative('offscreen', 'thumbnail', obsolete.signal);
    obsolete.abort();
    await assert.rejects(canceled, { name: 'AbortError' });
    await flushPromises();
    assert.equal(requests.length, 4, 'the fifth derivative waits for a slot');
    assert.equal(scope.bindInitialWorkspace([{ id: workspaceId, name: 'Synthetic studio' }], false), true);
    try {
        await transport.api.management.access.get();
        await transport.api.workspaces.get();
        await transport.api.workspaceOffers.get();
    } finally {
        held.forEach(slot => slot.resolve(new Response('synthetic')));
        await Promise.all([...fillers, preview]);
    }
    assert.deepEqual(requests.slice(4), [
        { path: '/management/access', workspace: workspaceId, bearer: 'Bearer synthetic' },
        { path: '/workspaces', workspace: null, bearer: 'Bearer synthetic' },
        { path: '/workspace-offers', workspace: null, bearer: 'Bearer synthetic' },
        { path: '/media/previews/capture/grid', workspace: workspaceId, bearer: 'Bearer synthetic' },
    ]);
});

function transportReads() {
    const requests: ReturnType<typeof Promise.withResolvers<Response>>[] = [];
    vi.stubGlobal('fetch', vi.fn(() => {
        const request = Promise.withResolvers<Response>();
        requests.push(request);
        return request.promise;
    }));
    return requests;
}

test('download HEAD and GET use the generated media URL and current auth headers without buffering the body', async () => {
    const body = new Response(new Uint8Array([5]));
    const requests: { url: string; method?: string; bearer: string | null; workspace: string | null }[] = [];
    vi.stubGlobal('fetch', vi.fn(async (url: string, init: RequestInit) => {
        const headers = new Headers(init.headers);
        requests.push({ url, method: init.method, bearer: headers.get('Authorization'), workspace: headers.get('X-ShutterSpool-Workspace') });
        return init.method === 'HEAD' ? new Response() : body;
    }));
    const { auth, scope, transport } = await client();
    assert.equal(scope.bindInitialWorkspace([{ id: workspaceId, name: 'Synthetic studio' }], false), true);
    const signal = new AbortController().signal;
    const url = `${location.origin}/media/captures/${member}/downloads/asset?assetId=${member}`;
    await transport.requestGalleryDownload(member, 'asset', member, 'HEAD', signal);
    auth.session.value = { ...sessionUser, access_token: 'fresh' } as User;
    assert.equal(await transport.requestGalleryDownload(member, 'asset', member, 'GET', signal), body);
    assert.equal(body.bodyUsed, false);
    assert.deepEqual(requests, [
        { url, method: 'HEAD', bearer: 'Bearer synthetic', workspace: workspaceId },
        { url, method: 'GET', bearer: 'Bearer fresh', workspace: workspaceId },
    ]);
});

test('access reads coalesce, revision changes clear private state once and keep the shared login', async () => {
    const requests = transportReads();
    const { auth, workspace } = await client();
    const cleared = vi.fn();
    const stop = auth.onAccessLost(cleared);
    try {
        const first = workspace.refreshWorkspaceAccess();
        const same = workspace.refreshWorkspaceAccess();
        await flushPromises();
        assert.equal(requests.length, 1);
        requests[0]!.resolve(access('Curator'));
        assert.equal(await first, true);
        assert.equal(await same, true);
        assert.equal(cleared.mock.calls.length, 0);
        const changed = workspace.refreshWorkspaceAccess();
        await flushPromises();
        requests[1]!.resolve(access('Viewer'));
        assert.equal(await changed, true);
        assert.equal(cleared.mock.calls.length, 1);
        assert.equal(workspace.mayCurate.value, false);
        assert.equal(workspace.workspaceAccessVersion.value, 1);
        assert.equal(auth.session.value, sessionUser);
    } finally { stop(); }
});

test('revocation fences an older access response and a timed-out authority read removes cached permission', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const requests = transportReads();
    const { auth, workspace } = await client();
    const first = workspace.refreshWorkspaceAccess();
    await flushPromises();
    requests[0]!.resolve(access('Owner'));
    assert.equal(await first, true);
    const pending = workspace.refreshWorkspaceAccess();
    await flushPromises();
    nuxt.runWithContext(() => workspace.closeWorkspaceAccess(true));
    requests[1]!.resolve(access('Owner'));
    assert.equal(await pending, false);
    assert.equal(workspace.workspaceAccess.value, undefined);
    assert.equal(auth.session.value, sessionUser);

    const restored = workspace.refreshWorkspaceAccess();
    await flushPromises();
    requests[2]!.resolve(access('Owner'));
    assert.equal(await restored, true);
    assert.equal(workspace.workspaceAccess.value?.role, 'Owner');
    const timeout = workspace.refreshWorkspaceAccess();
    await flushPromises();
    await vi.advanceTimersByTimeAsync(10_000);
    assert.equal(await timeout, false);
    assert.equal(workspace.workspaceAccess.value, undefined);
    assert.match(workspace.workspaceAccessError.value, /could not be checked/);
    requests[3]!.resolve(access('Owner'));
    await flushPromises();
    assert.equal(workspace.workspaceAccess.value, undefined, 'a late timed-out read cannot reopen the workspace');
});
