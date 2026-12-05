<script setup lang="ts">
import { api, cancellable, handleFailure } from '../lib/api';
import { accessGeneration, onAccessLost } from '../lib/session';
import { workspaceChangeError } from '../lib/workspace-permissions';
const props = defineProps<{ welcome?: boolean; email?: string }>();
const emit = defineEmits<{ joined: [workspaceId: string]; count: [count: number] }>();
type Offer = NonNullable<NonNullable<Awaited<ReturnType<typeof api.workspaceOffers.get>>>['items']>[number];
type JoinOperation = { id: string; workspaceId: string; operationId: string; expectedRevision: number; termsVersion?: string };
const offers = shallowRef<Offer[]>([]);
const incomplete = shallowRef(false);
const loading = shallowRef(false);
const busy = shallowRef(false);
const loaded = shallowRef(false);
const error = shallowRef('');
const feedback = shallowRef('');
const acceptedTerms = shallowRef<string[]>([]);
const revisedOffer = shallowRef<string>();
const revisedTermsHeading = useTemplateRef<HTMLHeadingElement[]>('revisedTermsHeading');
const pending = shallowRef<JoinOperation>();
let controller: AbortController | undefined;
let sequence = 0;
let disposed = false;
function offerKey(offer: Offer) { return `${offer.workspaceId}:${offer.id}`; }
function matchesOffer(offer: Offer, operation: JoinOperation) {
    return offer.id === operation.id && offer.workspaceId === operation.workspaceId;
}
function isCurrentAccess(access: number) { return !disposed && access === accessGeneration(); }
function availableTerms(offer: Offer) {
    return offer.terms?.version?.trim() && offer.terms.text?.trim() ? offer.terms : undefined;
}
function canJoin(offer: Offer) {
    return offer.status === 'pending' && offer.revision != null
        && (!offer.termsRequired || Boolean(availableTerms(offer) && acceptedTerms.value.includes(offerKey(offer))));
}
async function read() {
    controller?.abort(); controller = new AbortController();
    const request = ++sequence, access = accessGeneration(), signal = controller.signal;
    loading.value = true; error.value = '';
    try {
        const page = await api.workspaceOffers.get({ options: [cancellable(signal)] });
        if (!isCurrentAccess(access) || signal.aborted || request !== sequence) return false;
        if (!page?.items || typeof page.incomplete !== 'boolean') throw new Error('Invitations unavailable');
        acceptedTerms.value = [];
        offers.value = page.items; incomplete.value = page.incomplete; loaded.value = true;
        const count = offers.value.filter(offer => offer.status === 'pending').length;
        if (!incomplete.value || count) emit('count', count);
        return true;
    } catch (failure) {
        if (isCurrentAccess(access) && !signal.aborted && request === sequence) {
            handleFailure(failure); error.value = 'Workspace invitations could not be checked. Refresh invitations to try again.';
        }
        return false;
    } finally { if (request === sequence) loading.value = false; }
}
async function recoverTerms(operation: JoinOperation, current: Offer | undefined, access: number) {
    acceptedTerms.value = [];
    if (current && matchesOffer(current, operation) && current.termsRequired)
        offers.value = offers.value.map(item => matchesOffer(item, operation) ? current : item);
    else await read();
    if (!isCurrentAccess(access)) return;
    const refreshed = offers.value.find(item => matchesOffer(item, operation) && item.status === 'pending' && item.termsRequired);
    if (refreshed) revisedOffer.value = offerKey(refreshed);
    else feedback.value = 'Review the current invitation before trying to join again.';
}
async function recoverJoinFailure(failure: unknown, operation: JoinOperation, access: number) {
    if (!isCurrentAccess(access)) return;
    const status = handleFailure(failure);
    if (![400, 403, 404, 409].includes(status ?? 0)) {
        feedback.value = 'We could not confirm whether you joined. Choose Check membership before trying another invitation.';
        return;
    }
    pending.value = undefined;
    const problem = failure as { errorCode?: string; offer?: Offer };
    if (problem.errorCode === 'workspace-terms-required') {
        await recoverTerms(operation, problem.offer, access);
        return;
    }
    feedback.value = workspaceChangeError(failure) ?? 'You could not join this workspace. Review the invitation below or contact the workspace owner.';
    await read();
}
async function finishJoin(access: number) {
    if (!isCurrentAccess(access)) return;
    busy.value = false;
    if (!revisedOffer.value) return;
    await nextTick();
    if (isCurrentAccess(access)) revisedTermsHeading.value?.[0]?.focus();
}
async function join(offer?: Offer) {
    if (busy.value || loading.value || error.value || pending.value && offer) return;
    if (offer) {
        if (!canJoin(offer) || offer.revision == null) return;
        pending.value = {
            id: String(offer.id), workspaceId: String(offer.workspaceId), operationId: crypto.randomUUID(),
            expectedRevision: offer.revision, termsVersion: offer.termsRequired ? availableTerms(offer)?.version ?? undefined : undefined,
        };
    }
    const operation = pending.value;
    if (!operation) return;
    const access = accessGeneration(); busy.value = true; feedback.value = '';
    revisedOffer.value = undefined;
    try {
        const result = await api.workspaceOffers.byWorkspaceId(operation.workspaceId).byId(operation.id).accept.post({
            operationId: operation.operationId, expectedRevision: operation.expectedRevision,
            ...(operation.termsVersion ? { termsVersion: operation.termsVersion, acceptTerms: true } : {}),
        });
        if (!isCurrentAccess(access)) return;
        if (String(result?.operationId) !== operation.operationId || !['applied', 'existingMember'].includes(result?.status ?? '')) throw new Error('Join outcome unavailable');
        pending.value = undefined;
        feedback.value = 'Workspace membership confirmed. Refreshing your workspaces…';
        emit('joined', operation.workspaceId);
        await read();
    } catch (failure) {
        await recoverJoinFailure(failure, operation, access);
    } finally {
        await finishJoin(access);
    }
}
async function checkPrevious() { if (!busy.value && !loading.value && pending.value && await read()) await join(); }
onMounted(() => { void read(); });
const stop = onAccessLost(() => { sequence++; controller?.abort(); offers.value = []; acceptedTerms.value = []; revisedOffer.value = undefined; pending.value = undefined; loaded.value = false; loading.value = false; busy.value = false; });
onUnmounted(() => { disposed = true; sequence++; controller?.abort(); pending.value = undefined; stop(); });
</script>

<template>
    <section class="workspace-invitations" aria-labelledby="workspace-invitations-title" :aria-busy="loading || busy">
        <div class="actions"><h2 id="workspace-invitations-title">Workspace invitations</h2><button type="button" :disabled="loading || busy" @click="read">Refresh invitations</button></div>
        <p v-if="offers.length">Join only a workspace you recognize. Signing in or completing account setup does not join a workspace.</p>
        <p v-if="error" class="notice error" role="alert">{{ error }}</p>
        <p v-if="feedback" class="notice" role="status">{{ feedback }}</p>
        <button v-if="pending" type="button" :disabled="busy || loading" @click="checkPrevious">Check membership</button>
        <p v-if="loading && !loaded" role="status">Checking your invitations…</p>
        <p v-if="incomplete" class="notice" role="status">Some invitations could not be checked. Refresh to check again; listed invitations remain available.</p>
        <ul class="member-list">
            <li v-for="offer in offers" :key="offerKey(offer)" class="member-row" :class="{ 'trial-offer': offer.status === 'pending' && offer.termsRequired }">
                <div class="member-identity"><strong>{{ offer.workspaceName }}</strong><span>Offered role: {{ offer.role }}</span></div>
                <fieldset v-if="offer.status === 'pending' && offer.termsRequired" class="trial-terms" :disabled="busy || loading || !!error || !!pending">
                    <legend>Trial terms</legend>
                    <div v-if="revisedOffer === offerKey(offer)" class="notice trial-terms-update">
                        <h3 ref="revisedTermsHeading" tabindex="-1">{{ availableTerms(offer) ? 'Trial terms changed' : 'Trial terms need review' }}</h3>
                        <output v-if="availableTerms(offer)">Read the updated terms and accept them before joining.</output>
                    </div>
                    <template v-if="availableTerms(offer)">
                        <p class="muted trial-terms-version">Version {{ offer.terms?.version }}</p>
                        <p class="trial-terms-text">{{ offer.terms?.text }}</p>
                        <label class="trial-assent">
                            <input v-model="acceptedTerms" type="checkbox" :value="offerKey(offer)">
                            <span>I accept these trial terms for {{ offer.workspaceName }}.</span>
                        </label>
                    </template>
                    <p v-else class="muted">Trial terms are unavailable. Refresh invitations or contact the workspace owner.</p>
                </fieldset>
                <div class="member-actions"><button v-if="offer.status === 'pending'" type="button" :disabled="busy || loading || !!error || !!pending || !canJoin(offer)" @click="join(offer)">{{ busy && pending?.id === String(offer.id) ? 'Joining…' : 'Join workspace' }}</button><p v-else-if="offer.status === 'expired'" class="muted">This invitation has expired.</p><p v-else-if="offer.status !== 'accepted'" class="muted">This invitation is no longer available.</p><p v-else class="muted">Membership confirmed. Check your workspace list for access.</p></div>
            </li>
        </ul>
        <template v-if="loaded && !offers.length && !error && !incomplete"><p class="muted">{{ props.welcome ? 'You don’t belong to a workspace yet. Ask the person managing your workspace to invite you.' : 'You have no pending invitations.' }}</p><p v-if="props.welcome && props.email" class="muted">Ask them to invite {{ props.email }}.</p></template>
    </section>
</template>

<style scoped>
.workspace-invitations { max-width: 720px; width: calc(100% - 32px); margin: 32px auto; text-align: left; overflow-wrap: anywhere; }
.workspace-invitations > p { margin-block: 16px; }
.workspace-invitations .actions { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 12px; }
.workspace-invitations button { min-height: 44px; padding: 8px 12px; color: var(--text); background: var(--raised); border: 1px solid var(--border); border-radius: 6px; }
.workspace-invitations button:hover:enabled { border-color: var(--accent); }
.workspace-invitations button:disabled { opacity: .6; cursor: not-allowed; }
.workspace-invitations .trial-offer { grid-template-columns: minmax(0, 1fr); gap: 16px; }
.trial-terms { min-width: 0; border: 1px solid var(--border); border-radius: 10px; padding: 12px 16px 4px; }
.trial-terms legend { font-weight: 700; padding-inline: 4px; }
.trial-terms-update { margin-block: 0 12px; }
.trial-terms-update h3 { font-weight: 700; }
.trial-terms-update h3:focus { outline: none; }
.trial-terms-update:focus-within { outline: 2px solid var(--accent); outline-offset: 3px; }
.trial-terms-version { font-size: .875rem; }
.trial-terms-text { margin-block: 8px 12px; white-space: pre-wrap; }
.trial-assent { display: flex; align-items: flex-start; gap: 10px; padding-block: 12px; min-height: 44px; }
.trial-assent input { flex: 0 0 18px; width: 18px; height: 18px; margin-top: 2px; accent-color: var(--accent); }
</style>
