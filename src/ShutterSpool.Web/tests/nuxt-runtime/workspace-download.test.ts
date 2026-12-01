import { expect, test, vi } from 'vitest';
import { buttonIn, live, mountWorkspace, photo, transport } from './workspace-mount';

const jpeg = { id: 'jpeg', displayName: 'frame.jpg', variant: 'JPEG', isPrimary: true };
const raw = { id: 'raw', displayName: 'frame.nef', variant: 'RAW' };
const detail = (id: string, assets: typeof raw[]) => photo(id, {
    assets,
    previewAssetId: assets.find(asset => asset.variant === 'JPEG')?.id,
    retention: { disposition: 'active', availableOriginals: assets.map(asset => ({ assetId: asset.id, state: 'available' })) },
});

function browserActivation(isActive?: boolean) {
    const browser = Object.create(navigator);
    Object.defineProperty(browser, 'userActivation', { value: isActive === undefined ? undefined : { isActive } });
    vi.stubGlobal('navigator', browser);
}

test('Gallery exposes original variants once and disables JPEG choices on a RAW-only capture', async () => {
    transport.detail.mockImplementation(async id => detail(id, id === 'a' ? [jpeg, raw] : [raw]));
    const workspace = await mountWorkspace();
    await workspace.inspect('a');
    await workspace.click('Download photograph');
    let panel = workspace.view.get('dialog');
    expect(panel.text()).toContain('frame.nef');
    expect(panel.text()).toContain('Original JPEG');
    expect(panel.text()).toContain('camera or location metadata');
    expect(panel.text()).not.toContain('frame.jpg');
    await workspace.click('Close');
    await workspace.click('Return to Gallery grid');
    await workspace.inspect('b');
    await workspace.click('Download photograph');
    panel = workspace.view.get('dialog');
    expect(panel.text()).toContain('No primary JPEG is available');
    expect(panel.text()).toContain('frame.nef');
    expect(panel.text()).not.toContain('Default JPEG');
});

test('Gallery saves files one at a time and retries an unavailable file with fresh requests', async () => {
    const saved: number[] = [];
    const pick = vi.fn(async () => ({ createWritable: async () => new WritableStream<Uint8Array>({
        write(bytes) { saved.push(...bytes); },
    }) }));
    vi.stubGlobal('showSaveFilePicker', pick);
    const metadata = { 'Content-Disposition': 'attachment; filename="frame.jpg"' };
    transport.download.mockImplementation(async (id, _choice, _assetId, method) => {
        if (id === 'b' && transport.download.mock.calls.filter(call => call[0] === 'b').length === 1)
            return new Response(null, { status: 404 });
        if (method === 'HEAD') return new Response(null, { headers: metadata });
        return new Response(new Uint8Array([9]), { headers: { ...metadata, 'Content-Length': '1' } });
    });
    const workspace = await mountWorkspace();
    await workspace.view.get('[data-id="a"] .photo-select-action').trigger('click');
    await workspace.select('b');
    await workspace.click('Download selected');
    const panel = workspace.view.get('dialog').element;
    await buttonIn(panel, 'Default JPEG').trigger('click');
    await vi.waitFor(() => expect(saved).toEqual([9]));
    expect(transport.download.mock.calls.map(call => [call[0], call[3]])).toEqual([['a', 'HEAD'], ['a', 'GET']]);
    expect(pick).toHaveBeenCalledWith({ suggestedName: 'frame.jpg' });
    await vi.waitFor(() => expect(workspace.btn('Save next file').element.disabled).toBe(false));
    workspace.btn('Save next file').element.focus();
    await workspace.click('Save next file');
    expect(panel.textContent).toContain('This file is unavailable');
    expect(panel.contains(document.activeElement)).toBe(true);
    await workspace.click('Retry Photo b · Default JPEG');
    await vi.waitFor(() => expect(saved).toEqual([9, 9]));
    expect(transport.download.mock.calls.map(call => [call[0], call[3]])).toEqual([
        ['a', 'HEAD'], ['a', 'GET'], ['b', 'HEAD'], ['b', 'HEAD'], ['b', 'GET'],
    ]);
});

test.each([
    { reason: 'expired activation', initialPickerCalls: 0 },
    { reason: 'picker rejection', initialPickerCalls: 1 },
])('Gallery offers a fresh save click after $reason', async ({ initialPickerCalls }) => {
    const pick = vi.fn(async () => ({ createWritable: async () => new WritableStream<Uint8Array>() }));
    browserActivation(initialPickerCalls > 0);
    if (initialPickerCalls) pick.mockRejectedValueOnce(new DOMException('User activation required', 'SecurityError'));
    vi.stubGlobal('showSaveFilePicker', pick);
    transport.detail.mockImplementation(async id => detail(id, [jpeg]));
    transport.download.mockImplementation(async (_id, _choice, _assetId, method) => new Response(
        method === 'HEAD' ? null : new Uint8Array([9]),
        { headers: { 'Content-Disposition': 'attachment; filename="frame.jpg"', 'Content-Length': '1' } },
    ));
    const workspace = await mountWorkspace();
    await workspace.inspect('a');
    await workspace.click('Download photograph');
    const panel = workspace.view.get('dialog').element;
    await buttonIn(panel, 'Default JPEG').trigger('click');
    await vi.waitFor(() => expect(panel.textContent).toContain('Ready to save'));
    expect(pick).toHaveBeenCalledTimes(initialPickerCalls);
    expect(transport.download.mock.calls.map(call => call[3])).toEqual(['HEAD']);
    live.online.value = false;
    await vi.waitFor(() => expect(panel.textContent).toContain('Reconnect to continue downloads.'));
    expect(workspace.btn('Save file').element.disabled).toBe(true);
    live.online.value = true;
    await vi.waitFor(() => expect(workspace.btn('Save file').element.disabled).toBe(false));
    await workspace.click('Save file');
    await vi.waitFor(() => expect(panel.textContent).toContain('Saved'));
    expect(pick).toHaveBeenCalledTimes(initialPickerCalls + 1);
    expect(transport.download.mock.calls.map(call => call[3])).toEqual(['HEAD', 'GET']);
});

test.each([true, false, undefined])('Gallery hands off a bounded file with active browser gesture = %s', async isActive => {
    vi.stubGlobal('showSaveFilePicker', undefined);
    browserActivation(isActive);
    const createUrl = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:download');
    const handoff = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    transport.detail.mockImplementation(async id => detail(id, [jpeg]));
    transport.download.mockImplementation(async (_id, _choice, _assetId, method) => new Response(
        method === 'HEAD' ? null : new Uint8Array([9]),
        { headers: { 'Content-Disposition': 'attachment; filename="frame.jpg"', 'Content-Length': '1' } },
    ));
    const workspace = await mountWorkspace();
    await workspace.inspect('a');
    await workspace.click('Download photograph');
    await workspace.click('Default JPEG');
    if (!isActive) {
        await vi.waitFor(() => expect(workspace.btn('Send to browser').element.disabled).toBe(false));
        expect(handoff).not.toHaveBeenCalled();
        await workspace.click('Send to browser');
    }
    await vi.waitFor(() => expect(workspace.view.get('dialog').text()).toContain('Sent to browser'));
    expect(createUrl.mock.calls[0]?.[0]).toMatchObject({ size: 1 });
    expect(handoff).toHaveBeenCalledTimes(1);
    expect(handoff.mock.contexts[0].download).toBe('frame.jpg');
    expect(transport.download.mock.calls.map(call => call[3])).toEqual(['HEAD', 'GET']);
});

test('Gallery clears filtered-out photos from the selection count and download scope', async () => {
    transport.detail.mockImplementation(async id => detail(id, [jpeg]));
    const workspace = await mountWorkspace();
    await workspace.view.get('[data-id="a"] .photo-select-action').trigger('click');
    await workspace.select('b');
    expect(workspace.view.get('.bulk-bar').text()).toContain('2 selected');
    transport.page.mockResolvedValueOnce({ items: [photo('a')] });
    await workspace.click('Red');
    expect(workspace.view.get('.bulk-bar').text()).toContain('1 selected');
    await workspace.click('Download selected');
    expect(workspace.view.get('dialog').text()).toContain('Photo a');
    expect(workspace.view.get('dialog').text()).not.toContain('Photo b');
    await workspace.click('Close');
    transport.page.mockResolvedValueOnce({ items: [] });
    await workspace.click('Red');
    expect(workspace.view.get('.bulk-bar').text()).toContain('0 selected');
    expect(workspace.btn('Download selected').element.disabled).toBe(true);
});

test('identifies same-named originals separately and checks unknown-browser size before GET', async () => {
    transport.detail.mockImplementation(async id => detail(id, [raw, { ...raw, id: 'replay' }]));
    transport.download.mockResolvedValue(new Response(null, {
        headers: { 'Content-Disposition': 'attachment; filename="frame.nef"', 'Content-Length': String(512 * 1024 * 1024) },
    }));
    const workspace = await mountWorkspace();
    await workspace.inspect('a');
    await workspace.click('Download photograph');
    expect(workspace.btn('frame.nef · RAW 1')).toBeTruthy();
    await workspace.click('frame.nef · RAW 2');
    expect(workspace.view.get('dialog').text()).toContain('Use desktop Chrome over HTTPS for larger files.');
    expect(transport.download.mock.calls.map(call => call.slice(0, 4))).toEqual([['a', 'asset', 'replay', 'HEAD']]);
});

test('Viewer sees no download action in Gallery inspection', async () => {
    const workspace = await mountWorkspace({ role: 'Viewer' });
    await workspace.inspect('a');
    expect(workspace.view.find('[aria-label="Download photograph"]').exists()).toBe(false);
    expect(transport.download).not.toHaveBeenCalled();
});
