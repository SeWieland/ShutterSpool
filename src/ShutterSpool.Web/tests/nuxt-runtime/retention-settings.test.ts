import { attemptDisabledClick, button, click, management, mountEditor } from './editor-fixture';
import { flushPromises } from '@vue/test-utils';
import { expect, test, vi } from 'vitest';
import { clearPrivateAccess } from '../../app/lib/session';
import RetentionSettings from '../../app/components/RetentionSettings.vue';
import StorageCapacity from '../../app/components/StorageCapacity.vue';

const GiB = 1024 ** 3;
function storageDocument(active = true) {
    const ages = Object.fromEntries(['confirmed', 'noDelivery', 'waiting', 'heldOrUnfinished'].map(key => [key, { pressureAge: '01:00:00', ordinaryAge: '7.00:00:00' }]));
    return { settings: { revision: 5, automaticRemovalEnabled: false, trashRecoveryWindow: '3.00:00:00', restoreProtection: '3.00:00:00', galleryMaximum: '30.00:00:00', ...ages },
        quota: { revision: 6, quotaBytes: 10 * GiB, highWatermarkBytes: 9 * GiB, recoveryTargetBytes: 8 * GiB, isActive: active } };
}
async function storage({ get = vi.fn(() => storageDocument()), capacity = vi.fn(() => ({ observedAt: new Date(), unknownAccounting: false })),
    history = vi.fn(() => ({ items: [] })), preview = vi.fn(() => ({ complete: true })), put = vi.fn(), ...props } = {}) {
    management.retention = { settings: { get, put, preview: { post: preview } }, capacity: { get: capacity }, history: { get: history } };
    return mountEditor(RetentionSettings, { online: true, generation: 0, ...props }, { stubs: { PrivacyErasurePanel: true } });
}
function input(wrapper, label) {
    const field = wrapper.findAll('label').find(node => node.text().includes(label));
    expect(field, label).toBeDefined();
    return field.get('input');
}
const quota = wrapper => input(wrapper, 'Storage limit (GiB)');
async function review(wrapper) { await wrapper.get('form.storage-editor').trigger('submit'); await flushPromises(); }

test('settings require fresh impact acknowledgement and retain drafts during capacity reconciliation', async () => {
    const pending = Promise.withResolvers(), dirty = vi.fn();
    let complete = true;
    const preview = vi.fn(async () => ({ complete, impactAcknowledgementRequired: true, quotaActivationAcknowledgementRequired: false, plannedBytes: complete ? 2048 : null }));
    const put = vi.fn().mockRejectedValueOnce({ status: 503 }).mockReturnValueOnce(pending.promise);
    const wrapper = await storage({ preview, put, onDirty: dirty });
    await quota(wrapper).setValue(12);
    await click(wrapper, 'Refresh capacity');
    expect(quota(wrapper).element.value).toBe('12');
    await review(wrapper);
    expect(preview.mock.calls[0][0]).toMatchObject({ expectedSettingsRevision: 5, expectedQuotaRevision: 6, settings: { trashRecoveryWindow: '3.00:00:00' } });
    await click(wrapper, 'Save settings');
    expect(put).not.toHaveBeenCalled();
    await click(wrapper, 'Back to editing');
    complete = false;
    await input(wrapper, 'Allow automatic cleanup').setValue(true);
    await review(wrapper);
    await click(wrapper, 'Save settings');
    expect(put).not.toHaveBeenCalled();
    expect(wrapper.text()).toContain('estimate is incomplete');
    await click(wrapper, 'Back to editing');
    complete = true;
    await input(wrapper, 'Allow automatic cleanup').setValue(false);
    await review(wrapper);
    await input(wrapper, 'I understand').setValue(true);
    await click(wrapper, 'Save settings');
    expect(wrapper.text()).toContain('could not confirm');
    await review(wrapper);
    expect(put).toHaveBeenCalledTimes(1);
    await click(wrapper, 'Reload saved settings');
    await quota(wrapper).setValue(12);
    await review(wrapper);
    await input(wrapper, 'I understand').setValue(true);
    await click(wrapper, 'Save settings');
    expect(put).toHaveBeenCalledTimes(2);
    const before = dirty.mock.calls.length;
    wrapper.unmount();
    pending.resolve({ succeeded: true });
    await flushPromises();
    expect(dirty).toHaveBeenCalledTimes(before);
});

test('unknown storage allows acknowledged quota setup with cleanup off, then keeps cleanup blocked', async () => {
    let saved = storageDocument(false), unknown = true;
    const preview = vi.fn(body => ({ complete: false, plannedBytes: null, impactAcknowledgementRequired: true, quotaActivationAcknowledgementRequired: body.quota.isActive && !saved.quota.isActive }));
    const put = vi.fn(body => { saved = { settings: { ...body.settings, revision: 7 }, quota: { ...body.quota, revision: 8 } }; return { succeeded: true }; });
    const wrapper = await storage({ get: () => saved, capacity: () => ({ observedAt: new Date(), unknownAccounting: unknown }), preview, put });
    await quota(wrapper).setValue(3);
    await input(wrapper, 'Start cleanup above').setValue(2);
    await input(wrapper, 'Cleanup target (GiB)').setValue(1);
    await input(wrapper, 'Use a storage limit').setValue(true);
    await review(wrapper);
    await click(wrapper, 'Save settings');
    expect(put).not.toHaveBeenCalled();
    await input(wrapper, 'I understand').setValue(true);
    await click(wrapper, 'Save settings');
    expect(put.mock.calls[0][0]).toMatchObject({ quota: { quotaBytes: 3 * GiB, highWatermarkBytes: 2 * GiB, recoveryTargetBytes: GiB }, settings: { automaticRemovalEnabled: false } });
    expect(input(wrapper, 'Allow automatic cleanup').element.disabled).toBe(true);
    unknown = false;
    await click(wrapper, 'Refresh capacity');
    await input(wrapper, 'Allow automatic cleanup').setValue(true);
    await review(wrapper);
    expect(preview.mock.lastCall[0].settings.automaticRemovalEnabled).toBe(true);
    await click(wrapper, 'Save settings');
    expect(put).toHaveBeenCalledTimes(1);
});

test('active automatic cleanup needs a complete estimate even when no acknowledgement is required', async () => {
    const saved = storageDocument();
    saved.settings.automaticRemovalEnabled = true;
    let complete = false;
    const preview = vi.fn(() => ({ complete, impactAcknowledgementRequired: false, quotaActivationAcknowledgementRequired: false }));
    const put = vi.fn().mockResolvedValue({ succeeded: true });
    const wrapper = await storage({ get: () => saved, preview, put });
    await quota(wrapper).setValue(12);
    await review(wrapper);
    const reviewed = preview.mock.calls[0][0];
    expect(reviewed).toMatchObject({ settings: { automaticRemovalEnabled: true }, quota: { isActive: true, quotaBytes: 12 * GiB } });
    await attemptDisabledClick(button(wrapper, 'Save settings'));
    expect(put).not.toHaveBeenCalled();

    await click(wrapper, 'Back to editing');
    complete = true;
    await review(wrapper);
    expect(preview.mock.lastCall[0]).toEqual(reviewed);
    expect(button(wrapper, 'Save settings').element.disabled).toBe(false);
    await click(wrapper, 'Save settings');
    expect(put.mock.calls).toEqual([[{ ...reviewed, acknowledgeImpact: false }]]);
});

test('capacity refresh survives a failed settings read, keeps drafts, and keeps saving blocked', async () => {
    const get = vi.fn().mockResolvedValueOnce(storageDocument()).mockRejectedValue({ status: 503 });
    let usedBytes = 100;
    const preview = vi.fn();
    const wrapper = await storage({ get, preview, capacity: () => ({ observedAt: new Date(), usedBytes, unknownAccounting: true }) });
    await quota(wrapper).setValue(12);
    usedBytes = 200;
    await click(wrapper, 'Refresh capacity');
    expect(wrapper.getComponent(StorageCapacity).props('snapshot').usedBytes).toBe(200);
    expect(wrapper.getComponent(StorageCapacity).props('stale')).toBe(true);
    expect(quota(wrapper).element.value).toBe('12');
    expect(wrapper.text()).toContain('saved settings could not be checked');
    await review(wrapper);
    expect(preview).not.toHaveBeenCalled();
});

test('a successful retry clears stale refresh feedback and shows the refreshed timestamp', async () => {
    const retry = Promise.withResolvers();
    const capacity = vi.fn().mockResolvedValueOnce({ observedAt: new Date(), usedBytes: 50 }).mockRejectedValueOnce({ status: 503 }).mockReturnValueOnce(retry.promise);
    const wrapper = await storage({ capacity });
    await click(wrapper, 'Refresh capacity');
    expect(wrapper.text()).toContain('could not check storage');
    await click(wrapper, 'Refresh capacity');
    expect(button(wrapper, 'Refreshing…').attributes('aria-busy')).toBe('true');
    const observedAt = new Date();
    retry.resolve({ observedAt, usedBytes: 100 });
    await flushPromises();
    expect(wrapper.text()).not.toContain('could not check storage');
    expect(wrapper.getComponent(StorageCapacity).props()).toMatchObject({ snapshot: { observedAt, usedBytes: 100 }, stale: false });
    expect(button(wrapper, 'Refresh capacity').attributes('aria-busy')).toBe('false');
});

test('late refresh results after access loss cannot restore capacity or settings', async () => {
    const settings = Promise.withResolvers(), capacity = Promise.withResolvers();
    const wrapper = await storage({ get: () => settings.promise, capacity: () => capacity.promise });
    clearPrivateAccess();
    settings.resolve(storageDocument());
    capacity.resolve({ observedAt: new Date(), usedBytes: 50 });
    await flushPromises();
    expect(wrapper.find('form.storage-editor').exists()).toBe(false);
    expect(wrapper.getComponent(StorageCapacity).props('snapshot')).toBeUndefined();
});

test('access loss during settings hydration leaves refresh feedback cleared and skips history', async () => {
    const history = vi.fn();
    const onDirty = vi.fn();
    onDirty.mockImplementationOnce(() => clearPrivateAccess());
    const wrapper = await storage({ history, capacity: () => Promise.reject({ status: 503 }), onDirty });
    expect(onDirty).toHaveBeenCalled();
    expect(history).not.toHaveBeenCalled();
    expect(wrapper.find('form.storage-editor').exists()).toBe(false);
    expect(wrapper.find('.storage-settings > [role=status]').exists()).toBe(false);
});

test('settings access failure discards capacity from the same refresh and skips history', async () => {
    const history = vi.fn(() => ({ items: [] }));
    const get = vi.fn().mockResolvedValueOnce(storageDocument()).mockRejectedValueOnce({ status: 401 });
    const wrapper = await storage({ history, get, capacity: () => ({ observedAt: new Date(), usedBytes: 1024 }) });
    expect(wrapper.getComponent(StorageCapacity).props('snapshot').usedBytes).toBe(1024);
    await click(wrapper, 'Refresh capacity');
    expect(history).toHaveBeenCalledTimes(1);
    expect(wrapper.find('form.storage-editor').exists()).toBe(false);
    expect(wrapper.getComponent(StorageCapacity).props('snapshot')).toBeUndefined();
    expect(wrapper.find('.storage-settings > [role=status]').exists()).toBe(false);
});

test('Settings validation identifies the invalid field group without blaming valid quota values', async () => {
    const wrapper = await storage();
    await input(wrapper, 'Trash recovery (hours)').setValue(0);
    expect(wrapper.get('#retention-trash-error').text()).toMatch(/greater than zero/);
    expect(wrapper.find('#retention-quota-error').exists()).toBe(false);
    await input(wrapper, 'Trash recovery (hours)').setValue(72);
    await input(wrapper, 'Allow automatic cleanup').setValue(true);
    await input(wrapper, 'Use a storage limit').setValue(false);
    expect(wrapper.get('#retention-automatic-error').text()).toMatch(/storage limit.*automatic cleanup/);
    await input(wrapper, 'Use a storage limit').setValue(true);
    const age = wrapper.findAll('.cleanup-age-group')[2].get('input');
    await age.setValue(180);
    expect(wrapper.get('#retention-waiting-error').text()).toMatch(/no later than regular cleanup/);
    await age.setValue(24);
});

test('a workspace storage limit stays active and cannot exceed its assigned allocation', async () => {
    const saved = { ...storageDocument(), workspaceAllocatedBytes: 11 * GiB };
    const preview = vi.fn().mockResolvedValue({ complete: true });
    const wrapper = await storage({ get: () => saved, preview });
    expect(input(wrapper, 'Use a storage limit').element.disabled).toBe(true);
    expect(input(wrapper, 'Use a storage limit').element.checked).toBe(true);
    await quota(wrapper).setValue(12);
    expect(wrapper.get('#retention-quota-error').text()).toMatch(/assigned allocation/);
    await review(wrapper);
    expect(preview).not.toHaveBeenCalled();
    await quota(wrapper).setValue(11);
    expect(wrapper.find('#retention-quota-error').exists()).toBe(false);
    await review(wrapper);
    expect(preview.mock.calls[0][0].quota).toMatchObject({ isActive: true, quotaBytes: 11 * GiB });
});

test('preview sliders retain custom sizes and use the exact proposed Storage limit', async () => {
    const MiB = 1024 ** 2;
    const saved = { ...storageDocument(), serverMemoryCacheCeilingBytes: 150 * MiB,
        previewCache: { cacheMode: 'Memory', memoryCacheBytes: 96 * MiB, gridSize: { width: 500, height: 375 } },
        effectivePreviewCache: { cacheMode: 'Memory', memoryCacheBytes: 96 * MiB, gridSize: { width: 480, height: 480 },
            detailSize: { width: 2048, height: 2048 } }, restartRequired: true };
    const preview = vi.fn(() => ({ complete: true }));
    const wrapper = await storage({ get: () => saved, preview });
    const memory = input(wrapper, 'Memory budget');
    expect(memory.attributes('aria-valuetext')).toBe('96 MiB');
    expect(input(wrapper, 'Grid size').attributes('aria-valuetext')).toBe('Custom · 500 × 375 px');
    expect(input(wrapper, 'Detail size').attributes('aria-valuetext')).toBe('Medium · 2,048 px');
    expect(wrapper.text()).toContain('Saved changes need a restart');

    await input(wrapper, 'Cleanup target (GiB)').setValue(16 / 1024);
    await input(wrapper, 'Start cleanup above (GiB)').setValue(32 / 1024);
    const exactCap = 83 * MiB + 17;
    await quota(wrapper).setValue(exactCap / GiB);
    expect(memory.attributes('aria-invalid')).toBe('true');
    expect(button(wrapper, 'Review changes').element.disabled).toBe(true);
    await click(wrapper, 'Use available memory budget');
    expect(memory.attributes('aria-valuetext')).toBe('83 MiB (87,031,825 bytes)');
    await input(wrapper, 'Detail size').setValue(3);
    expect(input(wrapper, 'Detail size').attributes('aria-valuetext')).toBe('Large · 4,096 px');
    await review(wrapper);
    expect(preview.mock.lastCall?.[0]).toMatchObject({
        previewCache: { memoryCacheBytes: exactCap, gridSize: { width: 500, height: 375 }, detailSize: { width: 4096, height: 4096 } },
        quota: { quotaBytes: exactCap },
    });
    expect(wrapper.get('.storage-change-list').text()).toContain('4,096 px');
    expect(wrapper.get('.storage-change-list').text()).not.toContain('Grid size');
});

test('with Storage limit disabled the largest memory and Grid stops match the product maximums', async () => {
    const saved = { ...storageDocument(false), serverMemoryCacheCeilingBytes: 8 * GiB,
        previewCache: { cacheMode: 'Memory', memoryCacheBytes: GiB, gridSize: { width: 720, height: 720 } } };
    const preview = vi.fn(() => ({ complete: true }));
    const wrapper = await storage({ get: () => saved, preview });
    const memory = input(wrapper, 'Memory budget');
    const grid = input(wrapper, 'Grid size');
    expect(grid.attributes('aria-valuetext')).toBe('Custom · 720 px');
    await memory.setValue(memory.attributes('max'));
    await grid.setValue(grid.attributes('max'));
    expect(memory.attributes('aria-valuetext')).toBe('8 GiB');
    expect(grid.attributes('aria-valuetext')).toBe('Large · 1,024 px');
    await review(wrapper);
    expect(preview.mock.lastCall?.[0]).toMatchObject({
        previewCache: { memoryCacheBytes: 8 * GiB, gridSize: { width: 1024, height: 1024 } },
        quota: { isActive: false },
    });
});

test('a dormant budget survives unrelated saves and the sub-MiB ceiling can be selected before switching to Memory', async () => {
    const saved = { ...storageDocument(false), serverMemoryCacheCeilingBytes: 3581,
        previewCache: { cacheMode: 'Disk', memoryCacheBytes: 64 * 1024 ** 2 } };
    const preview = vi.fn(() => ({ complete: true }));
    const wrapper = await storage({ get: () => saved, preview });
    const memory = () => input(wrapper, 'Memory budget');
    expect(memory().attributes('aria-describedby')).toBe('preview-memory-limit preview-memory-conflict');
    expect(wrapper.get('#preview-memory-limit').text()).toContain('3,581 bytes');
    expect(wrapper.get('#preview-memory-conflict').text()).toContain('64 MiB');
    expect(memory().attributes('aria-invalid')).toBe('false');
    await input(wrapper, 'Protection after Restore (hours)').setValue(96);
    await review(wrapper);
    expect(preview.mock.lastCall?.[0]).toMatchObject({ previewCache: saved.previewCache });

    await click(wrapper, 'Back to editing');
    await wrapper.get('select').setValue('Memory');
    expect(memory().attributes('aria-describedby')).toBe('preview-memory-limit preview-memory-conflict');
    expect(memory().attributes('aria-invalid')).toBe('true');
    expect(wrapper.get('#preview-memory-conflict').text()).toContain('64 MiB');
    expect(button(wrapper, 'Review changes').element.disabled).toBe(true);
    await click(wrapper, 'Use available memory budget');
    await review(wrapper);
    expect(preview.mock.lastCall?.[0]).toMatchObject({ previewCache: { cacheMode: 'Memory', memoryCacheBytes: 3581 } });
});

test('dedicated review ignores unchanged settings and fences old estimates after editing and newer requests', async () => {
    const older = Promise.withResolvers(), newer = Promise.withResolvers();
    const preview = vi.fn().mockReturnValueOnce(older.promise).mockReturnValueOnce(newer.promise), put = vi.fn();
    const wrapper = await storage({ preview, put });
    await review(wrapper);
    expect(preview).not.toHaveBeenCalled();
    await quota(wrapper).setValue(11);
    await quota(wrapper).setValue(10);
    expect(wrapper.emitted('dirty')?.at(-1)).toEqual([false]);
    await quota(wrapper).setValue(12);
    await review(wrapper);
    expect(Object.isFrozen(preview.mock.calls[0][0])).toBe(true);
    await click(wrapper, 'Back to editing');
    expect(quota(wrapper).element.value).toBe('12');
    await quota(wrapper).setValue(13);
    await review(wrapper);
    newer.resolve({ complete: false, warnings: ['newer-estimate'] });
    await flushPromises();
    older.resolve({ complete: true, warnings: ['old-estimate'] });
    await flushPromises();
    expect(wrapper.text()).toContain('newer-estimate');
    expect(wrapper.text()).not.toContain('old-estimate');
    expect(preview.mock.calls[1][0].quota.quotaBytes).toBe(13 * GiB);
    await click(wrapper, 'Back to editing');
    await quota(wrapper).setValue(14);
    expect(wrapper.find('.storage-review').exists()).toBe(false);
    expect(put).not.toHaveBeenCalled();
});

test('late storage review after identity loss never restores the review or draft', async () => {
    const pending = Promise.withResolvers(), put = vi.fn();
    const wrapper = await storage({ preview: () => pending.promise, put });
    await quota(wrapper).setValue(12);
    await review(wrapper);
    clearPrivateAccess();
    pending.resolve({ complete: true });
    await flushPromises();
    expect(wrapper.find('.storage-review').exists()).toBe(false);
    expect(wrapper.find('form.storage-editor').exists()).toBe(false);
    expect(put).not.toHaveBeenCalled();
});

test('capacity refresh follows authoritative activation and deactivation without changing the editable baseline', async () => {
    for (const initial of [false, true]) {
        let active = initial, fail = '';
        const get = () => {
            if (fail === 'settings') throw { status: 503 };
            const saved = storageDocument(active);
            saved.quota.revision = active === initial ? 6 : 7;
            return saved;
        };
        const capacity = async () => { if (fail === 'capacity') throw { status: 503 }; return { observedAt: new Date(), unknownAccounting: false, blockers: active ? [] : ['quota-not-active'] }; };
        const wrapper = await storage({ get: async () => get(), capacity });
        await quota(wrapper).setValue(12);
        active = !initial;
        await click(wrapper, 'Refresh capacity');
        expect(wrapper.getComponent(StorageCapacity).props('quotaActive')).toBe(active);
        expect(input(wrapper, 'Use a storage limit').element.checked).toBe(initial);
        expect(quota(wrapper).element.value).toBe('12');
        expect(button(wrapper, /^Review changes/).element.disabled).toBe(true);
        fail = 'settings';
        await click(wrapper, 'Refresh capacity');
        expect(wrapper.getComponent(StorageCapacity).props()).toMatchObject({ quotaActive: active, stale: true });
        fail = 'capacity';
        active = initial;
        await click(wrapper, 'Refresh capacity');
        expect(wrapper.getComponent(StorageCapacity).props()).toMatchObject({ quotaActive: !initial, stale: true });
        expect(quota(wrapper).element.value).toBe('12');
        wrapper.unmount();
    }
});

test('camera slots share the workspace and leave the selected file limit unchanged', async () => {
    const MiB = 1024 ** 2;
    const saved = {
        ...storageDocument(), workspaceAllocatedBytes: 512 * MiB,
        quota: { revision: 6, quotaBytes: 512 * MiB, highWatermarkBytes: 400 * MiB, recoveryTargetBytes: 320 * MiB, isActive: true },
        cameraUploads: {
            maximumUploadBytes: 512 * MiB, maximumUploadBytesCeiling: 512 * MiB, deploymentMaximumUploadBytes: 2 * GiB,
            maximumConcurrentTransfers: 8, preferredMaximumConcurrentTransfers: 16, maximumConcurrentTransfersCeiling: 8, deploymentMaximumConcurrentTransfers: 128,
            initialUploadBytes: 64 * MiB, preferredInitialUploadBytes: 64 * MiB,
        },
    };
    const preview = vi.fn(() => ({ complete: true }));
    const put = vi.fn(() => ({ succeeded: true }));
    const get = vi.fn<() => typeof saved | Promise<typeof saved>>(() => saved);
    const wrapper = await storage({ get, preview, put });

    const size = input(wrapper, 'Maximum file size');
    const slots = input(wrapper, 'Simultaneous uploads');
    const start = input(wrapper, 'Upload start size');
    expect(start.attributes('aria-valuetext')).toBe('64 MiB');
    expect(start.attributes('aria-describedby')).toContain('camera-upload-start-hint');
    expect(size.attributes('aria-valuetext')).toBe('512 MiB');
    expect(slots.attributes('max')).toBe('8');
    const reservation = wrapper.get('output#camera-upload-reservation');
    expect(reservation.attributes('for')).toBe(`${size.attributes('id')} ${slots.attributes('id')} ${start.attributes('id')}`);
    expect(size.attributes('aria-describedby')).toBe('camera-upload-reservation');
    expect(slots.attributes('aria-describedby')).toContain('camera-upload-reservation');
    expect(reservation.text()).toContain('64 MiB');

    await start.setValue(0);
    expect(slots.attributes('max')).toBe('128');
    await slots.setValue(128);
    expect(size.attributes('aria-valuetext')).toBe('512 MiB');
    expect(reservation.text()).toContain('1 MiB');
    const refreshing = Promise.withResolvers<typeof saved>();
    get.mockReturnValueOnce(refreshing.promise);
    await click(wrapper, 'Refresh capacity');
    expect(slots.element.disabled).toBe(false);
    refreshing.resolve(saved);
    await flushPromises();
    expect(slots.element.value).toBe('128');

    const reloading = Promise.withResolvers<typeof saved>();
    get.mockReturnValueOnce(reloading.promise);
    await click(wrapper, 'Reload saved settings');
    expect(slots.element.disabled).toBe(true);
    reloading.resolve(saved);
    await flushPromises();
    expect(slots.element.value).toBe('8');
    await start.setValue(0);
    expect(start.attributes('aria-valuetext')).toBe('1 MiB');
    await slots.setValue(128);
    expect(start.attributes('aria-valuetext')).toBe('1 MiB');

    await review(wrapper);
    expect(wrapper.get('.storage-change-list').text()).toContain('Simultaneous uploads');
    expect(wrapper.get('.storage-change-list').text()).not.toContain('Maximum file size');
    expect(wrapper.get('.storage-change-list').text()).toContain('Upload start size');
    expect(wrapper.get('.storage-change-list .change-before').text()).toContain('8');
    expect(wrapper.get('.storage-change-list dd strong').text()).toContain('128');
    const cameraUploads = { maximumConcurrentTransfers: 128, initialUploadBytes: MiB };
    expect(preview.mock.lastCall?.[0]).toMatchObject({ cameraUploads });
    expect(preview.mock.lastCall?.[0].cameraUploads).not.toHaveProperty('maximumUploadBytes');
    await click(wrapper, 'Save settings');
    expect(put.mock.lastCall?.[0]).toMatchObject({ cameraUploads });
});

test('a quota-only change projects the saved preference without submitting a new one', async () => {
    const MiB = 1024 ** 2;
    const saved = {
        ...storageDocument(),
        quota: { revision: 6, quotaBytes: 512 * MiB, highWatermarkBytes: 400 * MiB, recoveryTargetBytes: 320 * MiB, isActive: true },
        cameraUploads: {
            maximumUploadBytes: 512 * MiB, maximumUploadBytesCeiling: 512 * MiB,
            preferredMaximumUploadBytes: 2 * GiB, deploymentMaximumUploadBytes: 2 * GiB,
            maximumConcurrentTransfers: 8, maximumConcurrentTransfersCeiling: 8,
            preferredMaximumConcurrentTransfers: 16, deploymentMaximumConcurrentTransfers: 128,
            initialUploadBytes: 64 * MiB, preferredInitialUploadBytes: 64 * MiB,
        },
    };
    const preview = vi.fn(() => ({ complete: true }));
    const wrapper = await storage({ get: () => saved, preview });

    await quota(wrapper).setValue(1.5);
    const size = input(wrapper, 'Maximum file size');
    expect(size.attributes('aria-valuetext')).toBe('1.5 GiB');
    await review(wrapper);
    expect(wrapper.get('.storage-change-list').text()).toContain('Maximum file size');
    expect(preview.mock.lastCall?.[0]).not.toHaveProperty('cameraUploads');

    await click(wrapper, 'Back to editing');
    await input(wrapper, 'Maximum file size').setValue(9);
    await click(wrapper, 'Restore saved file size');
    expect(input(wrapper, 'Maximum file size').attributes('aria-valuetext')).toBe('1.5 GiB');
    await input(wrapper, 'Maximum file size').setValue(9);
    await review(wrapper);
    expect(preview.mock.lastCall?.[0]).toMatchObject({
        cameraUploads: { maximumUploadBytes: 256 * MiB },
    });
});

test('the file size slider chooses fixed sizes below a non-preset storage limit', async () => {
    const saved = {
        ...storageDocument(),
        cameraUploads: {
            maximumUploadBytes: 512, maximumUploadBytesCeiling: 513, deploymentMaximumUploadBytes: 513,
            maximumConcurrentTransfers: 1, maximumConcurrentTransfersCeiling: 1, deploymentMaximumConcurrentTransfers: 16,
            initialUploadBytes: 512, preferredInitialUploadBytes: 512,
        },
    };
    const preview = vi.fn(() => ({ complete: true }));
    const wrapper = await storage({ get: () => saved, preview });
    const size = input(wrapper, 'Maximum file size');
    expect(size.element.value).toBe('9');

    await size.setValue(0);
    expect(size.attributes('aria-valuetext')).toBe('1 B');
    await size.setValue(7);
    expect(size.attributes('aria-valuetext')).toBe('128 B');
    await size.setValue(8);
    expect(size.attributes('aria-valuetext')).toBe('256 B');

    await review(wrapper);
    expect(preview.mock.lastCall?.[0]).toMatchObject({
        cameraUploads: { maximumUploadBytes: 256 },
    });
});


test('lowering maximum file size expands the slot range immediately', async () => {
    const MiB = 1024 ** 2;
    const saved = {
        ...storageDocument(), workspaceAllocatedBytes: 512 * MiB,
        quota: { revision: 6, quotaBytes: 512 * MiB, highWatermarkBytes: 400 * MiB, recoveryTargetBytes: 320 * MiB, isActive: true },
        cameraUploads: {
            maximumUploadBytes: 512 * MiB, maximumUploadBytesCeiling: 512 * MiB, deploymentMaximumUploadBytes: 512 * MiB,
            maximumConcurrentTransfers: 8, maximumConcurrentTransfersCeiling: 8, deploymentMaximumConcurrentTransfers: 64,
            initialUploadBytes: 64 * MiB, preferredInitialUploadBytes: 64 * MiB,
        },
    };
    const preview = vi.fn(() => ({ complete: true }));
    const wrapper = await storage({ get: () => saved, preview });
    const slots = input(wrapper, 'Simultaneous uploads');
    expect(slots.attributes('max')).toBe('8');
    expect(wrapper.get('#camera-upload-edge-ceiling').text()).toContain('64');
    await input(wrapper, 'Maximum file size').setValue(4);
    expect(input(wrapper, 'Upload start size').attributes('aria-valuetext')).toBe('10 MiB');
    expect(slots.attributes('max')).toBe('51');
    await slots.setValue(32);
    expect(input(wrapper, 'Upload start size').attributes('aria-valuetext')).toBe('10 MiB');
    await review(wrapper);
    expect(preview.mock.lastCall?.[0].cameraUploads).toEqual({ maximumUploadBytes: 10 * MiB, maximumConcurrentTransfers: 32, preferredValues: true });
});

test('a deliberate start-size selection is reviewable even at the current effective ceiling', async () => {
    const MiB = 1024 ** 2;
    const saved = {
        ...storageDocument(), workspaceAllocatedBytes: 512 * MiB,
        quota: { revision: 6, quotaBytes: 512 * MiB, highWatermarkBytes: 400 * MiB, recoveryTargetBytes: 320 * MiB, isActive: true },
        cameraUploads: {
            maximumUploadBytes: 32 * MiB, maximumUploadBytesCeiling: 512 * MiB, deploymentMaximumUploadBytes: 512 * MiB,
            maximumConcurrentTransfers: 16, maximumConcurrentTransfersCeiling: 16, deploymentMaximumConcurrentTransfers: 128,
            initialUploadBytes: 32 * MiB, preferredInitialUploadBytes: 64 * MiB,
        },
    };
    const preview = vi.fn(() => ({ complete: true }));
    const wrapper = await storage({ get: () => saved, preview });
    const start = input(wrapper, 'Upload start size');
    await start.setValue(4);
    await start.setValue(Number(start.attributes('max')));
    expect(start.attributes('aria-valuetext')).toBe('32 MiB');
    await review(wrapper);
    expect(wrapper.get('.storage-change-list').text()).toContain('Preferred upload start size');
    expect(preview.mock.lastCall?.[0].cameraUploads).toEqual({ initialUploadBytes: 32 * MiB, preferredValues: true });
});


test('an explicit start size survives later clamping in the same draft', async () => {
    const MiB = 1024 ** 2;
    const saved = {
        ...storageDocument(), workspaceAllocatedBytes: 512 * MiB,
        quota: { revision: 6, quotaBytes: 512 * MiB, highWatermarkBytes: 400 * MiB, recoveryTargetBytes: 320 * MiB, isActive: true },
        cameraUploads: {
            maximumUploadBytes: 512 * MiB, maximumUploadBytesCeiling: 512 * MiB, deploymentMaximumUploadBytes: 512 * MiB,
            maximumConcurrentTransfers: 8, maximumConcurrentTransfersCeiling: 8, deploymentMaximumConcurrentTransfers: 16,
            initialUploadBytes: 64 * MiB, preferredInitialUploadBytes: 64 * MiB,
        },
    };
    const preview = vi.fn(() => ({ complete: true }));
    const wrapper = await storage({ get: () => saved, preview });
    await input(wrapper, 'Upload start size').setValue(4);
    expect(input(wrapper, 'Upload start size').attributes('aria-valuetext')).toBe('16 MiB');
    await input(wrapper, 'Maximum file size').setValue(4);
    expect(input(wrapper, 'Upload start size').attributes('aria-valuetext')).toBe('10 MiB');
    await review(wrapper);
    expect(wrapper.get('.storage-change-list').text()).toContain('Preferred upload start size');
    expect(preview.mock.lastCall?.[0].cameraUploads).toEqual({ maximumUploadBytes: 10 * MiB, initialUploadBytes: 16 * MiB, preferredValues: true });
});


test('upload start size uses fixed presets from 1 to 100 MiB', async () => {
    const MiB = 1024 ** 2;
    const saved = {
        ...storageDocument(), workspaceAllocatedBytes: 10 * GiB,
        cameraUploads: {
            maximumUploadBytes: 2 * GiB, maximumUploadBytesCeiling: 10 * GiB, deploymentMaximumUploadBytes: 10 * GiB,
            maximumConcurrentTransfers: 4, maximumConcurrentTransfersCeiling: 16, deploymentMaximumConcurrentTransfers: 16,
            initialUploadBytes: 64 * MiB, preferredInitialUploadBytes: 64 * MiB,
        },
    };
    const wrapper = await storage({ get: () => saved });
    const start = input(wrapper, 'Upload start size');
    expect(start.attributes('max')).toBe('10');
    expect(start.element.value).toBe('8');
    await start.setValue(0);
    expect(start.attributes('aria-valuetext')).toBe('1 MiB');
    await start.setValue(5);
    expect(start.attributes('aria-valuetext')).toBe('24 MiB');
    await start.setValue(10);
    expect(start.attributes('aria-valuetext')).toBe('100 MiB');
});

test('a saved start preference above 100 MiB is capped without silently changing the preference', async () => {
    const MiB = 1024 ** 2;
    const saved = {
        ...storageDocument(), workspaceAllocatedBytes: 10 * GiB,
        cameraUploads: {
            maximumUploadBytes: 2 * GiB, maximumUploadBytesCeiling: 10 * GiB, deploymentMaximumUploadBytes: 10 * GiB,
            maximumConcurrentTransfers: 4, maximumConcurrentTransfersCeiling: 16, deploymentMaximumConcurrentTransfers: 16,
            initialUploadBytes: 100 * MiB, preferredInitialUploadBytes: 128 * MiB,
        },
    };
    const wrapper = await storage({ get: () => saved });
    const start = input(wrapper, 'Upload start size');
    expect(start.attributes('aria-valuetext')).toBe('100 MiB');
    expect(wrapper.text()).toContain('No changes to review.');
    await start.setValue(9);
    expect(start.attributes('aria-valuetext')).toBe('80 MiB');
    await start.setValue(10);
    expect(start.attributes('aria-valuetext')).toBe('100 MiB');
    expect(wrapper.text()).not.toContain('No changes to review.');
});


test('a saved sub-MiB start size remains reachable alongside the presets', async () => {
    const MiB = 1024 ** 2;
    const saved = {
        ...storageDocument(), workspaceAllocatedBytes: 10 * GiB,
        cameraUploads: {
            maximumUploadBytes: 2 * GiB, maximumUploadBytesCeiling: 10 * GiB, deploymentMaximumUploadBytes: 10 * GiB,
            maximumConcurrentTransfers: 4, maximumConcurrentTransfersCeiling: 16, deploymentMaximumConcurrentTransfers: 16,
            initialUploadBytes: MiB / 2, preferredInitialUploadBytes: MiB / 2,
        },
    };
    const wrapper = await storage({ get: () => saved });
    const start = input(wrapper, 'Upload start size');
    expect(start.element.value).toBe('0');
    await start.setValue(1);
    expect(start.attributes('aria-valuetext')).toBe('1 MiB');
    expect(start.element.value).toBe('1');
    await start.setValue(2);
    expect(start.attributes('aria-valuetext')).toBe('2 MiB');
    await start.setValue(0);
    expect(start.attributes('aria-valuetext')).toBe('512 KiB');
});


test('automatic cleanup narrows startup headroom immediately and preserves the invalid draft', async () => {
    const MiB = 1024 ** 2;
    const saved = {
        ...storageDocument(), workspaceAllocatedBytes: 10 * GiB,
        cameraUploads: {
            maximumUploadBytes: 2 * GiB, maximumUploadBytesCeiling: 10 * GiB, deploymentMaximumUploadBytes: 10 * GiB,
            maximumConcurrentTransfers: 16, maximumConcurrentTransfersCeiling: 16, deploymentMaximumConcurrentTransfers: 16,
            initialUploadBytes: 64 * MiB,
        },
    };
    const preview = vi.fn(() => ({ complete: true }));
    const wrapper = await storage({ get: () => saved, preview });
    const slots = input(wrapper, 'Simultaneous uploads');
    const start = input(wrapper, 'Upload start size');
    const budgetError = wrapper.get('output#camera-upload-budget-error');
    expect(budgetError.text()).toBe('');
    expect(slots.attributes('max')).toBe('16');
    await input(wrapper, 'Start cleanup above (GiB)').setValue(9.5);
    await input(wrapper, 'Allow automatic cleanup').setValue(true);
    expect(slots.attributes('max')).toBe('8');
    expect(wrapper.text()).toContain('8 of 16 preferred uploads fit');
    expect(start.attributes('aria-valuetext')).toBe('64 MiB');
    expect(wrapper.get('#camera-upload-reservation').text()).toContain('512 MiB');
    expect(wrapper.get('output#camera-upload-budget-error').element).toBe(budgetError.element);
    expect(budgetError.text()).toContain('lower the cleanup starting point');
    await review(wrapper);
    expect(preview).not.toHaveBeenCalled();

    await start.setValue(6);
    expect(start.attributes('aria-valuetext')).toBe('32 MiB');
    expect(budgetError.text()).toBe('');
    expect(slots.attributes('max')).toBe('16');
    expect(slots.element.value).toBe('16');
    await review(wrapper);
    expect(preview.mock.lastCall?.[0]).toMatchObject({
        settings: { automaticRemovalEnabled: true },
        quota: { highWatermarkBytes: 9.5 * GiB },
        cameraUploads: { initialUploadBytes: 32 * MiB, preferredValues: true },
    });
});

test('a legacy zero-budget workspace can review unrelated settings and recover its saved slots', async () => {
    const MiB = 1024 ** 2;
    const base = storageDocument();
    const saved = {
        ...base, workspaceAllocatedBytes: 10 * GiB,
        settings: { ...base.settings, automaticRemovalEnabled: true },
        quota: { ...base.quota, highWatermarkBytes: 10 * GiB },
        cameraUploads: {
            maximumUploadBytes: 2 * GiB, maximumUploadBytesCeiling: 10 * GiB, deploymentMaximumUploadBytes: 10 * GiB,
            maximumConcurrentTransfers: 0, preferredMaximumConcurrentTransfers: 16, maximumConcurrentTransfersCeiling: 0,
            deploymentMaximumConcurrentTransfers: 16, initialUploadBytes: 64 * MiB,
        },
    };
    const preview = vi.fn(() => ({ complete: true }));
    const wrapper = await storage({ get: () => saved, preview });

    const slots = input(wrapper, 'Simultaneous uploads');
    expect(slots.element.disabled).toBe(true);
    expect(slots.element.value).toBe('0');
    expect(wrapper.text()).toContain('New camera uploads are paused');
    await input(wrapper, 'Memory budget').setValue(7);
    await review(wrapper);
    expect(preview.mock.lastCall?.[0]).not.toHaveProperty('cameraUploads');

    await click(wrapper, 'Back to editing');
    await input(wrapper, 'Start cleanup above (GiB)').setValue(9);
    const restoredSlots = input(wrapper, 'Simultaneous uploads');
    expect(restoredSlots.attributes('max')).toBe('16');
    expect(restoredSlots.element.value).toBe('16');
    await review(wrapper);
    expect(preview.mock.lastCall?.[0]).toMatchObject({ quota: { highWatermarkBytes: 9 * GiB } });
    expect(preview.mock.lastCall?.[0]).not.toHaveProperty('cameraUploads');
});
