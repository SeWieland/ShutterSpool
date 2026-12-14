import assert from 'node:assert/strict';
import { mountSuspended } from '@nuxt/test-utils/runtime';
import { flushPromises, type DOMWrapper, type VueWrapper } from '@vue/test-utils';
import { afterEach, beforeEach, test, vi } from 'vitest';
import { nextTick } from 'vue';
import WorkspaceLeave from '../../app/components/WorkspaceLeave.vue';
import WorkspaceMembers from '../../app/components/WorkspaceMembers.vue';
import { workspaceAccess } from '../../app/lib/workspace-access';

const { management, refresh, close } = vi.hoisted(() => ({
    management: {
        members: { get: vi.fn(), byId: vi.fn() },
        viewerPolicy: { get: vi.fn(), put: vi.fn() },
        membership: { leave: { post: vi.fn() } },
    },
    refresh: vi.fn(),
    close: vi.fn(),
}));
vi.mock('../../app/lib/api', () => ({
    api: { management }, cancellable: (signal: AbortSignal) => ({ signal }),
    handleFailure: (error: { status?: number }) => error.status,
}));
vi.mock('../../app/lib/session', () => ({ accessGeneration: () => 0, onAccessLost: () => () => {} }));
vi.mock('../../app/lib/workspace-access', async () => {
    const { ref } = await import('vue');
    return { workspaceAccess: ref(), mayAdminister: ref(true), refreshWorkspaceAccess: refresh, closeWorkspaceAccess: close };
});

const mockOwner = {
    membershipId: 'owner', role: 'Owner' as const, revision: 4,
    capabilities: { canManageOwners: true, canAdminister: true, canManageMembers: true, canCurate: true },
    viewerPolicy: { includeUnreleased: false, revision: 4 },
};

let unmount: (() => void) | undefined;
const confirm = vi.fn<(message?: string) => boolean>();
beforeEach(() => {
    vi.resetAllMocks();
    workspaceAccess.value = structuredClone(mockOwner);
    management.members.get.mockResolvedValue({ items: [] });
    management.viewerPolicy.get.mockResolvedValue({ includeUnreleased: false, revision: 4 });
    refresh.mockResolvedValue(true);
    vi.stubGlobal('confirm', confirm.mockReturnValue(true));
});
afterEach(() => {
    unmount?.();
    unmount = undefined;
    vi.unstubAllGlobals();
});

type SearchScope = VueWrapper | DOMWrapper<Element>;
function button(scope: SearchScope, label: string) {
    const result = scope.findAll('button').find(item => item.text() === label);
    assert.ok(result, `Expected the ${label} button`);
    return result;
}
function member(id: string, changes = {}) {
    return { id, subject: `subject-${id}`, issuer: 'https://issuer.example.test', displayName: id, role: 'Viewer', revision: 2, isActive: true, ...changes };
}
function memberMenu(scope: SearchScope) {
    return scope.get<HTMLButtonElement>('button[aria-haspopup="menu"]');
}
function menuItems() {
    return [...document.querySelectorAll<HTMLElement>('[role="menuitem"]')];
}
async function openMemberMenu(scope: SearchScope) {
    await memberMenu(scope).trigger('click');
    await flushPromises();
}
async function selectMemberAction(label: string) {
    const item = menuItems().find(item => item.textContent?.trim() === label);
    assert.ok(item, `Expected the ${label} menu item`);
    item.click();
    await flushPromises();
}
async function members() {
    const wrapper = await mountSuspended(WorkspaceMembers, {
        route: '', props: { online: true, generation: 0 }, attachTo: document.body,
        global: { stubs: { WorkspaceInvitationManagement: true, UIcon: true } },
    });
    unmount = () => wrapper.unmount();
    await flushPromises();
    await vi.waitFor(() => {
        assert.equal(wrapper.findAll('.member-actions button[aria-haspopup="menu"]').length, wrapper.findAll('.member-actions').length);
    });
    function row(id: string) {
        const match = wrapper.findAll('.member-row').find(item => item.get('strong').text() === id);
        assert.ok(match, `Expected the ${id} member`);
        return match;
    }
    return {
        wrapper, row,
        role: (id: string) => row(id).get<HTMLSelectElement>('select'),
        visibility: () => wrapper.get<HTMLSelectElement>('.member-policy select'),
        jpegSharing: () => wrapper.get<HTMLButtonElement>('button[role="switch"][aria-describedby="viewer-jpeg-description"]'),
        act: async (label: string, scope: SearchScope = wrapper) => {
            await button(scope, label).trigger('click');
            await flushPromises();
        },
    };
}

test('background membership reconciliation preserves an unsaved role or Viewer visibility choice', async () => {
    management.members.get.mockResolvedValue({ items: [member('target')] });
    const view = await members();
    assert.equal(management.members.get.mock.calls.length, 1);
    await view.role('target').setValue('Curator');
    await view.visibility().setValue('true');
    await view.wrapper.setProps({ generation: 1 });
    await flushPromises();
    assert.equal(management.members.get.mock.calls.length, 1);
    assert.equal(view.role('target').element.value, 'Curator');
    assert.equal(view.visibility().element.value, 'true');
    assert.equal(management.viewerPolicy.put.mock.calls.length, 0);
});

test('member rows show verified contact and available joined dates without exposing sign-in identifiers', async () => {
    const membershipId = '93e8c1da-48e8-4690-ada9-1a2e8a509573';
    const subject = 'd83c7fc4-f659-4883-965a-813ef59242bf';
    management.members.get.mockResolvedValue({ items: [
        member('ada', { displayName: '  Ada Example  ', verifiedEmail: 'ada@example.test', joinedAt: new Date('2025-03-16T12:30:00Z'), role: 'Curator', revision: 7 }),
        member(membershipId, { displayName: '   ', subject, verifiedEmail: 'contact@example.test', joinedAt: null }),
        member('owner', { displayName: 'Lou', role: 'Owner', joinedAt: new Date(NaN) }),
        member('same', { displayName: ' Same@example.test ', verifiedEmail: 'same@example.test' }),
        member('inactive', { displayName: null, verifiedEmail: null, isActive: false }),
    ] });
    const view = await members();
    const [ada, emailOnly, owner, duplicate, inactive] = view.wrapper.findAll('.member-row');
    assert.ok(ada && emailOnly && owner && duplicate && inactive);
    assert.equal(ada.get('strong').text(), 'Ada Example');
    assert.equal(ada.get('button[aria-haspopup="menu"]').attributes('aria-label'), 'More actions for Ada Example (ada@example.test)');
    assert.equal(ada.findAll('.member-identity span').some(line => line.text() === 'ada@example.test'), true);
    assert.equal(ada.get('time').attributes('datetime'), '2025-03-16T12:30:00.000Z');
    assert.match(ada.get('time').text(), /2025/);
    assert.match(ada.text(), /Joined/);
    assert.equal(emailOnly.get('strong').text(), 'contact@example.test');
    assert.equal(emailOnly.get('select').attributes('aria-label'), 'Role for contact@example.test');
    assert.equal(owner.get('strong').text(), 'Lou · You');
    assert.equal(duplicate.text().match(/same@example\.test/gi)?.length, 1);
    assert.equal(inactive.get('strong').text(), 'Name unavailable');
    assert.equal(inactive.get('.member-identity span').text(), 'Viewer · Inactive');
    assert.equal(inactive.find('select').exists(), false);
    assert.equal(view.wrapper.findAll('.member-row time').length, 1);
    for (const identifier of [membershipId, subject, 'https://issuer.example.test']) {
        assert.equal(view.wrapper.html().includes(identifier), false);
    }
    confirm.mockReturnValueOnce(false).mockReturnValueOnce(false);
    await openMemberMenu(ada);
    await selectMemberAction('Make Owner…');
    assert.match(String(confirm.mock.lastCall?.[0]), /Make Ada Example \(ada@example\.test\) an Owner/);
    await openMemberMenu(emailOnly);
    await selectMemberAction('Remove member…');
    assert.match(String(confirm.mock.lastCall?.[0]), /Remove contact@example\.test from this workspace/);
    assert.equal(management.members.byId.mock.calls.length, 0);
});

test.each([
    { context: 'with a known date', joinedAt: new Date('2025-03-16T12:30:00Z'), details: ' who joined .*2025' },
    { context: 'without a known date', joinedAt: null, details: '' },
])('unnamed active members require explicit identity confirmation $context', async ({ joinedAt, details }) => {
    management.members.get.mockResolvedValue({ items: [member('unnamed', { displayName: null, joinedAt })] });
    const view = await members();
    const row = view.row('Name unavailable');
    assert.equal(memberMenu(row).attributes('aria-label'), 'More actions for unnamed Viewer');

    confirm.mockReturnValue(false);
    await view.role('Name unavailable').setValue('Curator');
    await view.act('Save role', row);
    assert.match(String(confirm.mock.lastCall?.[0]), new RegExp(`^Change the role for the unnamed Viewer${details} to Curator`));
    await openMemberMenu(row);
    await selectMemberAction('Remove member…');
    assert.match(String(confirm.mock.lastCall?.[0]), new RegExp(`^Remove the unnamed Viewer${details} from this workspace`));
    assert.match(String(confirm.mock.lastCall?.[0]), /no name or verified email/i);
    assert.equal(management.members.byId.mock.calls.length, 0);
});

test('saving one membership or Viewer policy preserves the other unsaved choices', async () => {
    const items = ['first', 'second'].map(id => member(id));
    const policy = { includeUnreleased: false, revision: 4 };
    const roles = vi.fn(async (id: string, body: { role: string; expectedRevision: number }) => {
        const saved = items.find(item => item.id === id)!;
        assert.equal(body.expectedRevision, saved.revision);
        saved.role = body.role;
        saved.revision++;
        return { status: 'applied' };
    });
    management.members.get.mockImplementation(async () => ({ items: structuredClone(items) }));
    management.members.byId.mockImplementation((id: string) => ({ role: { post: (body: Parameters<typeof roles>[1]) => roles(id, body) } }));
    management.viewerPolicy.get.mockImplementation(async () => ({ ...policy }));
    management.viewerPolicy.put.mockImplementation(async body => {
        assert.equal(body.expectedRevision, policy.revision);
        policy.includeUnreleased = body.includeUnreleased;
        policy.revision++;
        return { status: 'applied' };
    });
    const view = await members();
    await view.role('first').setValue('Curator');
    await view.role('second').setValue('Administrator');
    await view.visibility().setValue('true');
    await view.act('Save role', view.row('first'));
    assert.match(view.row('first').get('.member-identity span').text(), /Curator/);
    assert.equal(button(view.row('first'), 'Save role').element.disabled, true);
    assert.equal(view.role('second').element.value, 'Administrator');
    assert.equal(view.visibility().element.value, 'true');
    assert.equal(policy.includeUnreleased, false);

    await view.act('Save Viewer visibility');
    assert.equal(policy.revision, 5);
    assert.equal(policy.includeUnreleased, true);
    assert.equal(view.role('second').element.value, 'Administrator');
    await view.act('Save role', view.row('second'));
    assert.equal(button(view.row('second'), 'Save role').element.disabled, true);

    await view.role('first').setValue('Viewer');
    await view.act('Save role', view.row('first'));
    assert.equal(button(view.row('first'), 'Save role').element.disabled, true);
    assert.deepEqual(roles.mock.calls.map(([id, body]) => [id, body.role, body.expectedRevision]), [
        ['first', 'Curator', 2], ['second', 'Administrator', 2], ['first', 'Viewer', 3],
    ]);
    await view.visibility().setValue('false');
    await view.act('Save Viewer visibility');
    assert.deepEqual(management.viewerPolicy.put.mock.calls.map(([body]) => [body.includeUnreleased, body.expectedRevision]), [
        [true, 4], [false, 5],
    ]);
    assert.match(view.wrapper.get('.notice[role="status"]').text(), /Viewer visibility saved/);
});

test('Viewer JPEG sharing defaults off and saves independently of Viewer visibility', async () => {
    let policy: { includeUnreleased: boolean; allowViewerJpegDownloadsAndSharing?: boolean; revision: number } = { includeUnreleased: false, revision: 4 };
    management.viewerPolicy.get.mockImplementation(async () => ({ ...policy }));
    management.viewerPolicy.put.mockImplementation(async ({ expectedRevision, operationId, ...patch }) => {
        assert.equal(expectedRevision, policy.revision);
        assert.ok(operationId);
        policy = { ...policy, ...patch, revision: policy.revision + 1 };
        return { status: 'applied', viewerPolicy: { ...policy } };
    });
    const view = await members();
    assert.equal(view.jpegSharing().attributes('aria-checked'), 'false');
    assert.equal(view.jpegSharing().text(), 'Allow Viewer JPEG downloads and sharing');
    const description = view.jpegSharing().attributes('aria-describedby');
    assert.ok(description);
    assert.match(view.wrapper.get(`#${description}`).text(), /Original JPEG.*embedded camera or location metadata/);

    await view.visibility().setValue('true');
    await view.jpegSharing().trigger('click');
    await flushPromises();
    assert.equal(view.jpegSharing().attributes('aria-checked'), 'true');
    assert.equal(view.visibility().element.value, 'true');
    assert.equal(policy.includeUnreleased, false);

    await view.act('Save Viewer visibility');
    const patches = management.viewerPolicy.put.mock.calls.map(([{ operationId, ...patch }]) => patch);
    assert.deepEqual(patches, [
        { expectedRevision: 4, allowViewerJpegDownloadsAndSharing: true },
        { expectedRevision: 5, includeUnreleased: true },
    ]);
    assert.equal(policy.includeUnreleased, true);
    assert.equal(view.jpegSharing().attributes('aria-checked'), 'true');
});

test('Viewer JPEG sharing waits for current policy on conflict and uses a new command for the next change', async () => {
    const currentPolicy = Promise.withResolvers<{ includeUnreleased: boolean; allowViewerJpegDownloadsAndSharing: boolean; revision: number }>();
    management.viewerPolicy.put.mockRejectedValueOnce({ status: 409, errorCode: 'membership-conflict' });
    const view = await members();
    management.viewerPolicy.get.mockReturnValueOnce(currentPolicy.promise);

    await view.jpegSharing().trigger('click');
    await flushPromises();
    assert.equal(view.jpegSharing().attributes('aria-disabled'), 'true');
    assert.equal(view.jpegSharing().attributes('aria-checked'), 'false');
    assert.match(view.wrapper.text(), /changed elsewhere.*before trying again/);
    await view.jpegSharing().trigger('click');
    currentPolicy.resolve({ includeUnreleased: true, allowViewerJpegDownloadsAndSharing: true, revision: 5 });
    await flushPromises();
    assert.equal(view.visibility().element.value, 'true');
    assert.equal(view.jpegSharing().attributes('aria-checked'), 'true');
    assert.equal(view.jpegSharing().attributes('aria-disabled'), 'false');
    assert.equal(management.viewerPolicy.put.mock.calls.length, 1);

    management.viewerPolicy.get.mockResolvedValue({ includeUnreleased: true, allowViewerJpegDownloadsAndSharing: false, revision: 6 });
    management.viewerPolicy.put.mockResolvedValue({ status: 'applied' });
    await view.jpegSharing().trigger('click');
    await flushPromises();
    const [rejected, applied] = management.viewerPolicy.put.mock.calls.map(([body]) => body);
    assert.equal(rejected.expectedRevision, 4);
    assert.equal(applied.expectedRevision, 5);
    assert.equal(applied.allowViewerJpegDownloadsAndSharing, false);
    assert.notEqual(applied.operationId, rejected.operationId);
    assert.equal(view.jpegSharing().attributes('aria-checked'), 'false');
    assert.equal(view.visibility().element.value, 'true');
});

test('Owner saves the offline unlock requirement independently of a Viewer visibility draft', async () => {
    let policy = { includeUnreleased: false, requireDeviceUnlockForOfflineBrowsing: false, revision: 4 };
    management.viewerPolicy.get.mockImplementation(async () => ({ ...policy }));
    management.viewerPolicy.put.mockImplementation(async ({ expectedRevision, operationId, ...patch }) => {
        assert.equal(expectedRevision, policy.revision);
        assert.ok(operationId);
        policy = { ...policy, ...patch, revision: policy.revision + 1 };
        return { status: 'applied', viewerPolicy: { ...policy } };
    });
    const view = await members();
    const unlock = button(view.wrapper, 'Require device unlock for offline browsing');
    assert.equal(unlock.attributes('role'), 'switch');
    assert.equal(unlock.attributes('aria-checked'), 'false');

    await view.visibility().setValue('true');
    await view.act('Require device unlock for offline browsing');
    assert.equal(unlock.attributes('aria-checked'), 'true');
    assert.equal(view.visibility().element.value, 'true');
    assert.equal(policy.includeUnreleased, false);

    await view.act('Save Viewer visibility');
    const patches = management.viewerPolicy.put.mock.calls.map(([{ operationId, ...patch }]) => patch);
    assert.deepEqual(patches, [
        { expectedRevision: 4, requireDeviceUnlockForOfflineBrowsing: true },
        { expectedRevision: 5, includeUnreleased: true },
    ]);
    assert.equal(unlock.attributes('aria-checked'), 'true');
});

test('an Administrator cannot submit the offline unlock setting from a stale Owner control', async () => {
    management.viewerPolicy.get.mockResolvedValue({
        includeUnreleased: false, requireDeviceUnlockForOfflineBrowsing: true, revision: 4,
    });
    const view = await members();
    const stale = button(view.wrapper, 'Require device unlock for offline browsing');
    workspaceAccess.value = {
        ...mockOwner, role: 'Administrator',
        capabilities: { ...mockOwner.capabilities, canManageOwners: false },
    };
    await stale.trigger('click');
    await flushPromises();
    assert.doesNotMatch(view.wrapper.text(), /Require device unlock for offline browsing/);
    assert.equal(management.viewerPolicy.put.mock.calls.length, 0);
    assert.equal(view.jpegSharing().attributes('aria-disabled'), 'false');
});

test('membership reads keep edits made during a delayed read and explain drafts invalidated by changed authority', async () => {
    let items = ['changed', 'removed', 'inactive', 'unchanged'].map(id => member(id));
    let policy = { includeUnreleased: false, revision: 4 };
    management.members.get.mockImplementation(async () => ({ items: structuredClone(items) }));
    management.viewerPolicy.get.mockImplementation(async () => ({ ...policy }));
    const view = await members();
    const delayed = Promise.withResolvers<{ items: typeof items }>();
    management.members.get.mockReturnValueOnce(delayed.promise);
    // Dispatch edits queued in the same UI turn, before Vue renders the busy controls.
    const refresh = button(view.wrapper, 'Refresh members').trigger('click');
    await Promise.all([view.role('unchanged').setValue('Curator'), view.visibility().setValue('true'), refresh]);
    assert.equal(management.members.get.mock.calls.length, 2);
    delayed.resolve({ items: structuredClone(items) });
    await flushPromises();
    assert.equal(view.role('unchanged').element.value, 'Curator');
    assert.equal(view.visibility().element.value, 'true');

    for (const id of ['changed', 'removed', 'inactive']) await view.role(id).setValue('Curator');
    items = items.filter(item => item.id !== 'removed').map(item => {
        if (item.id === 'changed') return { ...item, role: 'Administrator', revision: 3 };
        if (item.id === 'inactive') return { ...item, isActive: false, revision: 3 };
        return item;
    });
    policy = { includeUnreleased: false, revision: 5 };
    await view.act('Refresh members');
    assert.equal(view.role('changed').element.value, 'Administrator');
    assert.equal(view.wrapper.findAll('.member-row strong').some(name => name.text() === 'removed'), false);
    assert.equal(view.row('inactive').find('select').exists(), false);
    assert.equal(view.role('unchanged').element.value, 'Curator');
    assert.equal(view.visibility().element.value, 'false');
    assert.match(view.wrapper.text(), /unsaved role choices.*reset/i);
    assert.match(view.wrapper.text(), /unsaved Viewer visibility.*reset/i);
});

test('uncertain self-leave retains its operation ID for an explicit outcome check and keeps last Owner failures actionable', async () => {
    const leave = management.membership.leave.post;
    leave.mockRejectedValueOnce({ status: 503 })
        .mockRejectedValueOnce({ status: 409, errorCode: 'last-owner' })
        .mockResolvedValueOnce({ status: 'applied' });
    const wrapper = await mountSuspended(WorkspaceLeave, { route: '', props: { online: true }, global: { stubs: { UIcon: true } } });
    unmount = () => wrapper.unmount();
    await button(wrapper, 'Leave workspace').trigger('click');
    await flushPromises();
    assert.match(wrapper.text(), /uncertain/);
    await button(wrapper, 'Check previous leave request').trigger('click');
    await flushPromises();
    assert.deepEqual(leave.mock.calls[1], leave.mock.calls[0]);
    assert.equal(leave.mock.calls[0]?.[0].expectedRevision, 4);
    assert.equal(confirm.mock.calls.length, 1);
    assert.match(wrapper.text(), /must keep an active Owner/);
    assert.equal(close.mock.calls.length, 0);
    await button(wrapper, 'Leave workspace').trigger('click');
    await flushPromises();
    assert.notEqual(leave.mock.calls[2]?.[0].operationId, leave.mock.calls[1]?.[0].operationId);
    assert.equal(confirm.mock.calls.length, 2);
    assert.deepEqual(close.mock.calls, [[true]]);
});

test('only an Owner can promote, promotion uses a separate explicit confirmation and uncertain checks keep the same command', async () => {
    const promote = vi.fn().mockRejectedValue({ status: 503 });
    const changeRole = vi.fn();
    management.members.get.mockResolvedValue({ items: [member('target', { role: 'Curator', revision: 7 }), member('other')] });
    management.members.byId.mockReturnValue({ promoteOwner: { post: promote }, role: { post: changeRole } });
    const view = await members();
    await openMemberMenu(view.row('target'));
    const stalePromotion = menuItems().find(item => item.textContent?.trim() === 'Make Owner…');
    assert.ok(stalePromotion);
    workspaceAccess.value!.capabilities.canManageOwners = false;
    stalePromotion.click();
    await flushPromises();
    assert.equal(promote.mock.calls.length, 0);
    assert.equal(confirm.mock.calls.length, 0);
    await openMemberMenu(view.row('target'));
    assert.deepEqual(menuItems().map(item => item.textContent?.trim()), ['Remove member…']);
    menuItems()[0]!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await flushPromises();
    await vi.waitFor(() => assert.ok(document.activeElement === memberMenu(view.row('target')).element, 'Escape restores focus to the member menu button'));
    workspaceAccess.value!.capabilities.canManageOwners = true;
    await nextTick();
    await view.role('other').setValue('Curator');
    await openMemberMenu(view.row('target'));
    await selectMemberAction('Make Owner…');
    assert.equal(promote.mock.calls.length, 1);
    assert.deepEqual(management.members.byId.mock.calls, [['target']]);
    assert.equal(promote.mock.calls[0]?.[0].confirmed, true);
    assert.equal(promote.mock.calls[0]?.[0].expectedRevision, 7);
    assert.match(String(confirm.mock.lastCall?.[0]), /Owners can appoint and remove other Owners/);
    await view.act('Check previous change');
    assert.deepEqual(promote.mock.calls[1], promote.mock.calls[0]);
    const competing = button(view.row('other'), 'Save role').element;
    assert.equal(competing.disabled, true);
    competing.dispatchEvent(new Event('click', { bubbles: true }));
    await flushPromises();
    assert.equal(changeRole.mock.calls.length, 0);
    assert.equal(promote.mock.calls.length, 2);
});

test('member actions distinguish Owners and Administrators and use the selected role for demotion', async () => {
    const changeRole = vi.fn().mockResolvedValue({ status: 'applied' });
    management.members.get.mockResolvedValue({ items: [member('Lou', { role: 'Owner', revision: 6 }), member('Rae'), member('Lee', { isActive: false })] });
    management.members.byId.mockReturnValue({ role: { post: changeRole } });
    const view = await members();
    const owner = view.row('Lou');
    const viewer = view.row('Rae');
    const trigger = memberMenu(owner);
    assert.equal(trigger.attributes('aria-label'), 'More actions for Lou');
    assert.equal(view.role('Lou').attributes('aria-label'), 'Demote to role for Lou');
    assert.equal(owner.findAll('button').some(item => item.text() === 'Save role'), false);
    assert.equal(view.row('Lee').find('button').exists(), false);

    await view.role('Lou').setValue('Viewer');
    trigger.element.focus();
    await trigger.trigger('keydown', { key: 'ArrowDown' });
    await flushPromises();
    assert.equal(trigger.attributes('aria-expanded'), 'true');
    assert.deepEqual(menuItems().map(item => item.textContent?.trim()), ['Demote Owner…', 'Remove member…']);
    await selectMemberAction('Demote Owner…');
    assert.match(String(confirm.mock.lastCall?.[0]), /Demote Lou from Owner to Viewer/);
    assert.deepEqual(management.members.byId.mock.calls, [['Lou']]);
    assert.deepEqual(changeRole.mock.calls.map(([body]) => [body.role, body.expectedRevision]), [['Viewer', 6]]);

    workspaceAccess.value = { ...mockOwner, role: 'Administrator', capabilities: { ...mockOwner.capabilities, canManageOwners: false } };
    await nextTick();
    assert.equal(owner.find('select').exists(), false);
    assert.equal(owner.find('button').exists(), false);
    await openMemberMenu(viewer);
    await view.wrapper.setProps({ online: false });
    const [offlineRemoval] = menuItems();
    assert.ok(offlineRemoval);
    assert.equal(offlineRemoval.getAttribute('aria-disabled'), 'true');
    offlineRemoval.click();
    assert.equal(confirm.mock.calls.length, 1);
    offlineRemoval.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await flushPromises();
    await openMemberMenu(viewer);
    assert.equal(memberMenu(viewer).attributes('aria-expanded'), 'false');
    assert.equal(menuItems().length, 0);
    assert.equal(view.role('Rae').element.disabled, true);
});

test('removing a member uses the row revision and keeps keyboard focus in the roster', async () => {
    const removing = Promise.withResolvers<{ status: string }>();
    const remove = vi.fn().mockReturnValue(removing.promise);
    management.members.get.mockResolvedValueOnce({ items: [member('Rae', { revision: 9 })] })
        .mockResolvedValueOnce({ items: [member('Rae', { revision: 10, isActive: false })] });
    management.members.byId.mockReturnValue({ remove: { post: remove } });
    const view = await members();
    await openMemberMenu(view.row('Rae'));
    await selectMemberAction('Remove member…');
    assert.match(String(confirm.mock.lastCall?.[0]), /Remove Rae from this workspace/);
    assert.deepEqual(management.members.byId.mock.calls, [['Rae']]);
    assert.equal(remove.mock.lastCall?.[0].expectedRevision, 9);
    assert.ok(remove.mock.lastCall?.[0].operationId);
    const heading = view.wrapper.get('h3[tabindex="-1"]');
    await vi.waitFor(() => assert.ok(document.activeElement === heading.element, 'Focus moves to the roster heading while the menu button is disabled'));

    removing.resolve({ status: 'applied' });
    await flushPromises();
    assert.equal(view.row('Rae').find('button').exists(), false);
    assert.match(view.row('Rae').text(), /Inactive/);
    assert.ok(document.activeElement === heading.element, 'Focus stays in the roster after the member menu is removed');
});
