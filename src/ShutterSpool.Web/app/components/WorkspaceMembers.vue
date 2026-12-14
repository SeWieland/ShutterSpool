<script setup lang="ts">
import type { DropdownMenuItem } from '@nuxt/ui';
import { api, cancellable, handleFailure } from '../lib/api';
import { accessGeneration, onAccessLost } from '../lib/session';
import { workspaceAccess, mayAdminister, refreshWorkspaceAccess } from '../lib/workspace-access';
import { workspaceChangeError, type WorkspaceRole } from '../lib/workspace-permissions';
const props = defineProps<{ online: boolean; generation: number }>();
type Member = NonNullable<NonNullable<Awaited<ReturnType<typeof api.management.members.get>>>['items']>[number];
const members = ref<Member[]>([]);
const membersHeading = useTemplateRef('membersHeading');
const joinedDateFormat = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium' });
const roster = computed(() => members.value.map(member => {
    const { name, email, actionLabel } = memberIdentity(member);
    const joined = memberJoinDate(member);
    return { member, name, email, actionLabel: actionLabel ?? `unnamed ${member.role}`, joined };
}));
const roles = reactive<Record<string, Exclude<WorkspaceRole, 'Owner'>>>({});
const includeUnreleased = ref(false);
const savedIncludeUnreleased = ref(false);
const allowJpegSharing = ref(false);
const requireDeviceUnlock = shallowRef<boolean>();
const canManageOwners = computed(() => workspaceAccess.value?.capabilities.canManageOwners === true);
const canSetOfflineUnlock = computed(() => canManageOwners.value && requireDeviceUnlock.value !== undefined);
const policyRevision = ref<number>();
const loading = ref(false);
const busy = ref(false);
const feedback = ref('');
const error = ref('');
const loaded = ref(false);
const hasDraft = computed(() => includeUnreleased.value !== savedIncludeUnreleased.value || members.value.some(member => roles[String(member.id)] !== roleChoice(member)));
type PolicyChange = { includeUnreleased: boolean } | { allowViewerJpegDownloadsAndSharing: boolean } | { requireDeviceUnlockForOfflineBrowsing: boolean };
type Pending = { operationId: string; expectedRevision: number } & ({ kind: 'policy'; change: PolicyChange } | { kind: 'role'; id: string; role: Exclude<WorkspaceRole, 'Owner'> } | { kind: 'promote' | 'remove'; id: string });
const pending = shallowRef<Pending>();
const controlsDisabled = computed(() => busy.value || loading.value || !!error.value || !!pending.value || !props.online);
let sequence = 0;
let disposed = false;
let controller: AbortController | undefined;
function memberIdentity(member: Member) {
    const verifiedEmail = member.verifiedEmail?.trim() || undefined;
    const name = member.displayName?.trim() || verifiedEmail;
    const email = verifiedEmail?.toLowerCase() !== name?.toLowerCase() ? verifiedEmail : undefined;
    return { name, email, actionLabel: email ? `${name} (${email})` : name };
}
function memberJoinDate(member: Member) {
    const date = member.joinedAt;
    return date instanceof Date && Number.isFinite(date.getTime())
        ? { value: date.toISOString(), label: joinedDateFormat.format(date) }
        : undefined;
}
function confirmMemberAction(member: Member, message: (label: string) => string) {
    const { actionLabel } = memberIdentity(member);
    if (actionLabel) return window.confirm(message(actionLabel));

    const joined = memberJoinDate(member);
    const joinedSuffix = joined ? ` who joined ${joined.label}` : '';
    const label = `the unnamed ${member.role}${joinedSuffix}`;
    return window.confirm(`${message(label)}\n\nThis row has no name or verified email. Confirm who the member is before continuing.`);
}
function roleChoice(member: Member) { return (member.role === 'Owner' ? 'Administrator' : member.role) as Exclude<WorkspaceRole, 'Owner'>; }
function editable(member: Member) {
    return member.isActive && (member.role !== 'Owner' || canManageOwners.value);
}
function memberActions(member: Member): DropdownMenuItem[] {
    const disabled = controlsDisabled.value;
    const actions: DropdownMenuItem[] = [];
    if (canManageOwners.value) {
        actions.push(member.role === 'Owner'
            ? { label: 'Demote Owner…', disabled, onSelect: () => changeRole(member) }
            : { label: 'Make Owner…', disabled, onSelect: () => promote(member) });
    }
    actions.push({ label: 'Remove member…', color: 'error', disabled, onSelect: () => remove(member) });
    return actions;
}
function restoreMenuFocus(event: Event, member: Member) {
    // Nuxt UI restores focus to the trigger. Use the heading when that trigger is disabled or gone.
    if (!controlsDisabled.value && members.value.some(current => current.id === member.id && editable(current))) return;
    event.preventDefault();
    membersHeading.value?.focus();
}
function validMember(member: Member) {
    return member.id && member.issuer && member.subject && Number.isSafeInteger(member.revision)
        && ['Owner', 'Administrator', 'Curator', 'Viewer'].includes(member.role ?? '') && typeof member.isActive === 'boolean';
}
function mergeRoleDrafts(savedMembers: Member[]) {
    const previous = new Map(members.value.map(member => [String(member.id), member]));
    let reset = false;
    for (const member of savedMembers) {
        const id = String(member.id);
        const prior = previous.get(id);
        const choice = roles[id];
        const draft = prior && choice !== roleChoice(prior);
        const unchanged = prior && prior.revision === member.revision && prior.role === member.role && prior.isActive === member.isActive;
        if (!(draft && unchanged && editable(member))) {
            const savedRole = roleChoice(member);
            if (draft && choice !== savedRole) reset = true;
            roles[id] = savedRole;
        }
        previous.delete(id);
    }
    for (const [id, member] of previous) {
        if (roles[id] !== roleChoice(member)) reset = true;
        delete roles[id];
    }
    return reset;
}
function mergeViewerVisibility(savedVisibility: boolean, savedRevision: number) {
    const draft = includeUnreleased.value !== savedIncludeUnreleased.value;
    const unchanged = policyRevision.value === savedRevision && savedIncludeUnreleased.value === savedVisibility;
    const reset = draft && !unchanged && includeUnreleased.value !== savedVisibility;
    if (!draft || !unchanged) includeUnreleased.value = savedVisibility;
    savedIncludeUnreleased.value = savedVisibility;
    policyRevision.value = savedRevision;
    return reset;
}
async function read() {
    if (!mayAdminister.value || !props.online) return;
    controller?.abort(); controller = new AbortController();
    const request = ++sequence, access = accessGeneration(), signal = controller.signal;
    loading.value = true; error.value = '';
    try {
        const config = { options: [cancellable(signal)] };
        const [page, policy] = await Promise.all([api.management.members.get(config), api.management.viewerPolicy.get(config)]);
        if (disposed || signal.aborted || request !== sequence || access !== accessGeneration()) return;
        if (!page?.items || !Number.isSafeInteger(policy?.revision) || typeof policy?.includeUnreleased !== 'boolean'
            || page.items.some(member => !validMember(member))) throw new Error('Membership unavailable');
        const resetRoles = mergeRoleDrafts(page.items);
        const resetPolicy = mergeViewerVisibility(policy.includeUnreleased, policy.revision!);
        allowJpegSharing.value = policy.allowViewerJpegDownloadsAndSharing === true;
        const offlineUnlock = policy.requireDeviceUnlockForOfflineBrowsing;
        requireDeviceUnlock.value = typeof offlineUnlock === 'boolean' ? offlineUnlock : undefined;
        members.value = page.items;
        if (resetRoles) feedback.value += `${feedback.value ? ' ' : ''}Some unsaved role choices were reset because those memberships changed or are no longer editable.`;
        if (resetPolicy) feedback.value += `${feedback.value ? ' ' : ''}Your unsaved Viewer visibility choice was reset because the policy changed elsewhere.`;
        loaded.value = true;
    } catch (failure) {
        if (!disposed && !signal.aborted && request === sequence && access === accessGeneration()) { handleFailure(failure); error.value = 'Members and workspace policy could not be loaded. Refresh to try again.'; }
    } finally { if (request === sequence) loading.value = false; }
}
function requestChange(operation: Pending) {
    const body = { operationId: operation.operationId, expectedRevision: operation.expectedRevision };
    if (operation.kind === 'policy') return api.management.viewerPolicy.put({ ...body, ...operation.change });

    const member = api.management.members.byId(operation.id);
    switch (operation.kind) {
        case 'role': return member.role.post({ ...body, role: operation.role });
        case 'promote': return member.promoteOwner.post({ ...body, confirmed: true });
        case 'remove': return member.remove.post(body);
    }
}
async function refreshMembership(isCurrent: () => boolean) {
    await refreshWorkspaceAccess();
    if (isCurrent()) await read();
}
async function submit(change?: Pending) {
    if (busy.value || loading.value || error.value || !props.online || !mayAdminister.value || pending.value && change) return;
    const operation = pending.value ?? change;
    if (!operation) return;
    if (operation.kind === 'policy' && 'requireDeviceUnlockForOfflineBrowsing' in operation.change && !canSetOfflineUnlock.value) return;
    pending.value = operation;
    const access = accessGeneration();
    const isCurrent = () => !disposed && access === accessGeneration();
    busy.value = true;
    feedback.value = '';
    try {
        const result = await requestChange(operation);
        if (!isCurrent()) return;
        if (result?.status !== 'applied') throw new Error('Membership outcome unavailable');
        pending.value = undefined;
        if (operation.kind === 'policy' && !('includeUnreleased' in operation.change)) {
            feedback.value = 'requireDeviceUnlockForOfflineBrowsing' in operation.change
                ? 'Offline browsing setting saved.'
                : 'Viewer JPEG download and sharing setting saved.';
            const policy = result.viewerPolicy;
            // Keep a visibility draft if the reread confirms this tab's policy revision.
            if (policyRevision.value === operation.expectedRevision && policy?.includeUnreleased === savedIncludeUnreleased.value && typeof policy.revision === 'number') {
                policyRevision.value = policy.revision;
            }
        } else {
            feedback.value = operation.kind === 'policy' ? 'Viewer visibility saved.' : 'Membership change saved.';
        }
        await refreshMembership(isCurrent);
    } catch (failure) {
        if (!isCurrent()) return;
        const status = handleFailure(failure);
        if (![403, 404, 409].includes(status ?? 0)) {
            feedback.value = 'The outcome is uncertain. Check the previous change before submitting another action.';
            return;
        }
        pending.value = undefined;
        feedback.value = workspaceChangeError(failure) ?? 'This change is no longer permitted. Review the refreshed membership and workspace policy.';
        await refreshMembership(isCurrent);
    } finally { if (isCurrent()) busy.value = false; }
}
function changeRole(member: Member) {
    const role = roles[String(member.id)];
    if (controlsDisabled.value || !mayAdminister.value || !editable(member) || member.revision == null || !role || role === member.role) return;
    if (member.role === 'Owner') {
        if (!confirmMemberAction(member, label => `Demote ${label} from Owner to ${role}? Another Owner must remain.`)) return;
    } else if (!memberIdentity(member).actionLabel && !confirmMemberAction(member, label => `Change the role for ${label} to ${role}?`)) return;
    void submit({ kind: 'role', id: String(member.id), role, operationId: crypto.randomUUID(), expectedRevision: member.revision });
}
function promote(member: Member) {
    if (controlsDisabled.value || !mayAdminister.value || !canManageOwners.value || !member.isActive || member.role === 'Owner' || member.revision == null) return;
    if (!confirmMemberAction(member, label => `Make ${label} an Owner? Owners can appoint and remove other Owners and control all workspace settings.`)) return;
    void submit({ kind: 'promote', id: String(member.id), operationId: crypto.randomUUID(), expectedRevision: member.revision });
}
function remove(member: Member) {
    if (controlsDisabled.value || !mayAdminister.value || !editable(member) || member.revision == null) return;
    if (!confirmMemberAction(member, label => `Remove ${label} from this workspace? Their future access will end. Work already admitted may finish. Another Owner must remain.`)) return;
    void submit({ kind: 'remove', id: String(member.id), operationId: crypto.randomUUID(), expectedRevision: member.revision });
}
function savePolicy(change: PolicyChange) {
    if (policyRevision.value == null) return;
    void submit({ kind: 'policy', operationId: crypto.randomUUID(), expectedRevision: policyRevision.value, change });
}
watch(() => props.generation, () => { if (!busy.value && !pending.value && !hasDraft.value) void read(); });
onMounted(() => { void read(); });
const stop = onAccessLost(() => { sequence++; controller?.abort(); members.value = []; pending.value = undefined; });
onUnmounted(() => { disposed = true; sequence++; controller?.abort(); pending.value = undefined; stop(); });
</script>

<template>
    <section class="workspace-members" aria-label="Workspace members" :aria-busy="loading || busy">
        <div class="actions"><p class="muted">Roles apply only to this workspace.</p><button type="button" :disabled="loading || busy || !online" @click="read">Refresh members</button></div>
        <p v-if="error" class="notice error" role="alert">{{ error }}</p>
        <p v-if="feedback" class="notice" role="status">{{ feedback }}</p>
        <button v-if="pending" type="button" :disabled="busy || !online" @click="submit()">Check previous change</button>
        <p v-if="loading && !loaded" role="status">Loading members and workspace policy…</p>
        <template v-if="loaded">
            <section class="member-policy" aria-labelledby="viewer-visibility-title">
                <h3 id="viewer-visibility-title">Viewer visibility</h3>
                <p>Released only shows active, released photographs that are not currently rejected. The broader setting also shows unreleased and rejected active photographs. This applies to every Viewer in this workspace; neither setting includes Trash.</p>
                <label>Photographs visible to Viewers<select v-model="includeUnreleased" :disabled="controlsDisabled"><option :value="false">Released only</option><option :value="true">Also unreleased and rejected</option></select></label>
                <button type="button" :disabled="controlsDisabled" @click="savePolicy({ includeUnreleased })">Save Viewer visibility</button>
                <div class="policy-toggle-row">
                    <button type="button" role="switch" class="policy-toggle" :aria-checked="allowJpegSharing" aria-describedby="viewer-jpeg-description"
                        :aria-disabled="controlsDisabled" @click="savePolicy({ allowViewerJpegDownloadsAndSharing: !allowJpegSharing })">
                        <span class="policy-toggle-track" aria-hidden="true"></span>
                        Allow Viewer JPEG downloads and sharing
                    </button>
                    <p id="viewer-jpeg-description" class="muted">This includes the Original JPEG and any embedded camera or location metadata.</p>
                </div>
            </section>
            <section v-if="canSetOfflineUnlock" class="member-policy" aria-labelledby="offline-browsing-title">
                <h3 id="offline-browsing-title">Offline browsing</h3>
                <div class="policy-toggle-row">
                    <button type="button" role="switch" class="policy-toggle" :aria-checked="requireDeviceUnlock" aria-describedby="offline-unlock-description"
                        :aria-disabled="controlsDisabled" @click="savePolicy({ requireDeviceUnlockForOfflineBrowsing: !requireDeviceUnlock })">
                        <span class="policy-toggle-track" aria-hidden="true"></span>
                        Require device unlock for offline browsing
                    </button>
                    <p id="offline-unlock-description" class="muted">When on, everyone in this workspace must unlock their phone to view offline photos, including when returning to the app.</p>
                </div>
            </section>
            <h3 ref="membersHeading" tabindex="-1">Members</h3>
            <ul class="member-list">
                <li v-for="{ member, name, email, actionLabel, joined } in roster" :key="String(member.id)" class="member-row">
                    <div class="member-identity">
                        <strong>{{ name ?? 'Name unavailable' }}<template v-if="String(member.id) === workspaceAccess?.membershipId"> · You</template></strong>
                        <span v-if="email" class="muted">{{ email }}</span>
                        <span class="muted">{{ member.role }}{{ member.isActive ? '' : ' · Inactive' }}<template v-if="joined"> · Joined <time :datetime="joined.value">{{ joined.label }}</time></template></span>
                    </div>
                    <div v-if="editable(member)" class="member-actions">
                        <label>
                            {{ member.role === 'Owner' ? 'Demote to' : 'Role' }}
                            <select v-model="roles[String(member.id)]" :aria-label="member.role === 'Owner' ? `Demote to role for ${actionLabel}` : `Role for ${actionLabel}`" :disabled="controlsDisabled">
                                <option>Administrator</option>
                                <option>Curator</option>
                                <option>Viewer</option>
                            </select>
                        </label>
                        <button v-if="member.role !== 'Owner'" type="button" :disabled="controlsDisabled || roles[String(member.id)] === member.role" @click="changeRole(member)">Save role</button>
                        <LazyUDropdownMenu :items="memberActions(member)" :disabled="controlsDisabled"
                            :content="{ align: 'end', onCloseAutoFocus: (event: Event) => restoreMenuFocus(event, member) }">
                            <button type="button" :aria-label="`More actions for ${actionLabel}`" title="More actions">
                                <UIcon name="i-lucide-ellipsis" aria-hidden="true" />
                            </button>
                        </LazyUDropdownMenu>
                    </div>
                </li>
            </ul>
            <p v-if="!members.length" class="muted">No members were returned. Refresh before changing access.</p>
            <WorkspaceInvitationManagement :online="online" :generation="generation" />
        </template>
    </section>
</template>

<style scoped>
.member-identity { gap: 4px; }
.member-actions { display: flex; flex-wrap: wrap; align-items: flex-end; justify-content: flex-end; }
.member-actions label { flex: 1 1 130px; min-width: 0; }
</style>
