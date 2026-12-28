<script setup lang="ts">
import { settingsChanges, storageMessage, historyStatus, reviewEstimates, type SettingFormat } from '../lib/storage-presentation';
import { api, cancellable, handleFailure } from '../lib/api';
import { accessGeneration, onAccessLost } from '../lib/session';
import { durationHours, durationFromHours } from '../lib/retention';
import { formatFileSize } from '../lib/workspace-interactions';
const emit = defineEmits<{ dirty: [value: boolean] }>();
const props = defineProps<{ online: boolean; generation: number }>();
type Settings = NonNullable<Awaited<ReturnType<typeof api.management.retention.settings.get>>>;
type Capacity = NonNullable<Awaited<ReturnType<typeof api.management.retention.capacity.get>>>;
type History = NonNullable<Awaited<ReturnType<typeof api.management.retention.history.get>>>;
type Impact = NonNullable<Awaited<ReturnType<typeof api.management.retention.settings.preview.post>>>;
const settings = ref<Settings>();
const capacity = ref<Capacity>();
const capacityQuotaActive = computed(() => Array.isArray(capacity.value?.blockers) ? !capacity.value.blockers.includes('quota-not-active') : undefined);
const history = ref<History>();
const impact = ref<Impact>();
const estimates = computed(() => reviewEstimates(impact.value));
const baseline = ref<unknown>();
const reviewDraft = ref<ReturnType<typeof body>>();
const stage = ref<'editing' | 'review'>('editing');
const reviewing = ref(false);
const reviewHeading = ref<HTMLElement>();
const reviewTrigger = ref<HTMLButtonElement>();
let reviewSequence = 0;
let editorScroll = 0;
let editorFocus: HTMLElement | undefined;
let historySequence = 0;

const quotaGiB = ref(0);
const highGiB = ref(0);
const recoveryGiB = ref(0);
const workspaceAllocationBytes = computed(() => settings.value?.workspaceAllocatedBytes ?? undefined);
const workspaceAllocationGiB = computed(() => workspaceAllocationBytes.value === undefined ? undefined : workspaceAllocationBytes.value / 1024 ** 3);
const automatic = ref(false);
const quotaActive = ref(false);
const cameraDraft = ref<{ maximumUploadBytes: number; maximumConcurrentTransfers: number; initialUploadBytes: number }>();
const MiB = 1024 ** 2;
const GiB = 1024 * MiB;
const startPresets = [1, 2, 4, 8, 16, 24, 32, 48, 64, 80, 100].map(size => size * MiB);
const quotaBytes = computed(() => Math.round(quotaGiB.value * GiB));
const highWatermarkBytes = computed(() => Math.round(highGiB.value * GiB));
const cameraLimits = computed(() => {
    const saved = settings.value?.cameraUploads;
    const draft = cameraDraft.value;
    if (!saved || !draft) return;

    const allocation = workspaceAllocationBytes.value ?? saved.deploymentMaximumUploadBytes ?? saved.maximumUploadBytesCeiling ?? 0;
    const fileCeiling = Math.min(allocation, quotaActive.value ? quotaBytes.value : Infinity);
    const edgeCeiling = saved.deploymentMaximumConcurrentTransfers ?? 0;
    if (!Number.isFinite(fileCeiling) || fileCeiling <= 0 || edgeCeiling <= 0) return;

    const budget = Math.max(0, fileCeiling - (automatic.value ? highWatermarkBytes.value : 0));
    const maximumUploadBytes = Math.min(draft.maximumUploadBytes, fileCeiling);
    const initialCeiling = Math.min(maximumUploadBytes, saved.maximumInitialUploadBytes ?? 100 * MiB);
    const initialUploadBytes = Math.min(draft.initialUploadBytes, initialCeiling);
    const slotCeiling = Math.min(edgeCeiling, Math.floor(budget / initialUploadBytes));
    const required = draft.maximumConcurrentTransfers * initialUploadBytes;
    const maximumConcurrentTransfers = Math.min(draft.maximumConcurrentTransfers, slotCeiling);
    const filePresets = powersOfTwo(fileCeiling);
    const savedFileSize = saved.preferredMaximumUploadBytes ?? saved.maximumUploadBytes ?? 0;
    if (savedFileSize > 0 && savedFileSize <= fileCeiling) filePresets.push(savedFileSize);
    if (fileCeiling >= 10 * MiB) filePresets.push(10 * MiB);
    const startCeiling = Math.min(initialCeiling, budget);
    const allowedStarts = startCeiling < MiB ? powersOfTwo(startCeiling) : startPresets.filter(value => value <= startCeiling);
    const savedStartSize = saved.preferredInitialUploadBytes ?? saved.initialUploadBytes ?? 0;
    if (savedStartSize > 0 && savedStartSize <= startCeiling) allowedStarts.push(savedStartSize);

    return { slotCeiling, edgeCeiling, budget, required, maximumUploadBytes, maximumConcurrentTransfers, initialUploadBytes,
        preferredSlots: draft.maximumConcurrentTransfers,
        canRestoreFileSize: savedFileSize > fileCeiling && draft.maximumUploadBytes !== savedFileSize,
        fileRange: sizeRange(filePresets, maximumUploadBytes),
        initialRange: sizeRange(allowedStarts, initialUploadBytes) };
});
function powersOfTwo(ceiling: number) {
    const sizes: number[] = [];
    for (let size = ceiling < MiB ? 1 : MiB; size <= ceiling; size *= 2) sizes.push(size);
    return sizes;
}
function sizeRange(presets: number[], value: number) {
    // An effective size can be off-preset when a saved value or the workspace limit is off-preset.
    const options = [...new Set([...presets, value])].sort((a, b) => a - b);
    return { options, ticks: options.length - 1, tick: options.indexOf(value) };
}
function selectCameraSize(field: 'maximumUploadBytes' | 'initialUploadBytes', event: Event) {
    const limits = cameraLimits.value;
    const draft = cameraDraft.value;
    if (!limits || !draft) return;
    const range = field === 'maximumUploadBytes' ? limits.fileRange : limits.initialRange;
    const value = range.options[(event.target as HTMLInputElement).valueAsNumber];
    if (value !== undefined) draft[field] = value;
}
function selectUploadSlots(event: Event) {
    if (cameraDraft.value) cameraDraft.value.maximumConcurrentTransfers = (event.target as HTMLInputElement).valueAsNumber;
}
function restoreSavedFileSize() {
    const saved = settings.value?.cameraUploads;
    const value = saved?.preferredMaximumUploadBytes ?? saved?.maximumUploadBytes;
    if (cameraDraft.value && value !== undefined && value !== null) cameraDraft.value.maximumUploadBytes = value;
}
function useAvailableUploadSlots() {
    if (cameraDraft.value && cameraLimits.value?.slotCeiling) {
        cameraDraft.value.maximumConcurrentTransfers = cameraLimits.value.slotCeiling;
    }
}
const cameraPreferenceChanges = computed(() => {
    const saved = settings.value?.cameraUploads;
    const draft = cameraDraft.value;
    if (!saved || !draft) return {};
    return {
        ...(draft.maximumUploadBytes !== (saved.preferredMaximumUploadBytes ?? saved.maximumUploadBytes) ? { maximumUploadBytes: draft.maximumUploadBytes } : {}),
        ...(draft.maximumConcurrentTransfers !== (saved.preferredMaximumConcurrentTransfers ?? saved.maximumConcurrentTransfers) ? { maximumConcurrentTransfers: draft.maximumConcurrentTransfers } : {}),
        ...(draft.initialUploadBytes !== (saved.preferredInitialUploadBytes ?? saved.initialUploadBytes) ? { initialUploadBytes: draft.initialUploadBytes } : {}),
    };
});
const cameraBudgetChanged = computed(() => {
    const savedQuota = settings.value?.quota;
    const savedAutomatic = settings.value?.settings?.automaticRemovalEnabled === true;
    return Object.keys(cameraPreferenceChanges.value).length > 0
        || quotaActive.value !== (savedQuota?.isActive === true)
        || (quotaActive.value && quotaBytes.value !== savedQuota?.quotaBytes)
        || automatic.value !== savedAutomatic
        || (automatic.value && highWatermarkBytes.value !== savedQuota?.highWatermarkBytes);
});
const cacheMode = ref<'Disk' | 'Memory'>('Disk');
const memoryBytes = ref(64 * MiB);
const savedMemoryBytes = computed(() => settings.value?.previewCache?.memoryCacheBytes ?? 64 * MiB);
const maximumMemoryBytes = 8 * GiB;
const memoryCeiling = computed(() => Math.max(0, Math.min(maximumMemoryBytes,
    settings.value?.serverMemoryCacheCeilingBytes ?? maximumMemoryBytes, quotaActive.value ? quotaBytes.value : Infinity)));
const memoryPresets = powersOfTwo(maximumMemoryBytes);
function previewMemorySize(bytes?: number | null) {
    const formatted = formatFileSize(bytes, 3);
    if (bytes == null || bytes < 1024) return formatted;
    let unit = 1024;
    if (bytes >= GiB) unit = GiB;
    else if (bytes >= MiB) unit = MiB;
    const scaled = bytes * 1000;
    return scaled % unit === 0 ? formatted : `${formatted} (${bytes.toLocaleString('en')} bytes)`;
}
const memorySelection = computed(() => Math.min(memoryBytes.value, memoryCeiling.value));
const memoryRange = computed(() => sizeRange([
    ...memoryPresets.filter(value => value <= memoryCeiling.value),
    memoryCeiling.value,
    ...(savedMemoryBytes.value <= memoryCeiling.value ? [savedMemoryBytes.value] : []),
], memorySelection.value));
function selectMemoryBudget(event: Event) {
    const bytes = memoryRange.value.options[(event.target as HTMLInputElement).valueAsNumber];
    if (bytes !== undefined) memoryBytes.value = bytes;
}
function memoryValidationError() {
    const preserveDormant = cacheMode.value === 'Disk' && memoryBytes.value === savedMemoryBytes.value;
    if (preserveDormant || memoryBytes.value <= memoryCeiling.value) return '';
    return 'Choose a memory budget within the available limit before reviewing these changes.';
}
type PreviewSize = { width: number; height: number };
type PreviewProfile = 'gridSize' | 'detailSize';
const profilePresets = { gridSize: [240, 360, 480, 1024], detailSize: [1024, 1536, 2048, 4096] };
const profileLabels = { gridSize: 'Grid size', detailSize: 'Detail size' };
const sizeNames = ['Tiny', 'Small', 'Medium', 'Large'];
const profileDraft = reactive<Partial<Record<PreviewProfile, PreviewSize>>>({});
function readSize(value: { width?: number | null; height?: number | null } | null | undefined) {
    return value?.width && value.height ? { width: value.width, height: value.height } : undefined;
}
function sameSize(left?: PreviewSize, right?: PreviewSize) {
    return left?.width === right?.width && left?.height === right?.height;
}
function pixelSize(size: PreviewSize) {
    return size.width === size.height
        ? `${size.width.toLocaleString('en')} px`
        : `${size.width.toLocaleString('en')} × ${size.height.toLocaleString('en')} px`;
}
function deployedSize(profile: PreviewProfile) {
    const medium = profilePresets[profile][2]!;
    return readSize(settings.value?.effectivePreviewCache?.[profile]) ?? { width: medium, height: medium };
}
const profileRanges = computed(() => (Object.keys(profilePresets) as PreviewProfile[]).map(profile => {
    const original = readSize(settings.value?.previewCache?.[profile]) ?? deployedSize(profile);
    const selected = profileDraft[profile] ?? original;
    const options = profilePresets[profile].map((width, index) => ({
        width, height: width, name: sizeNames[index],
    }));
    if (!options.some(option => sameSize(option, original))) options.push({ ...original, name: 'Custom' });
    options.sort((left, right) => Math.max(left.width, left.height) - Math.max(right.width, right.height));
    const index = options.findIndex(option => sameSize(option, selected));
    return { profile, label: profileLabels[profile], options, index,
        valueText: `${options[index]?.name} · ${pixelSize(selected)}` };
}));
function selectProfileSize(range: typeof profileRanges.value[number], event: Event) {
    const stop = range.options[(event.target as HTMLInputElement).valueAsNumber];
    if (!stop) return;
    const { width, height } = stop;
    const saved = readSize(settings.value?.previewCache?.[range.profile]);
    profileDraft[range.profile] = !saved && sameSize(stop, deployedSize(range.profile)) ? undefined : { width, height };
}
const trashHours = ref(0);
const restoreHours = ref(0);
const galleryDays = ref(0);
const lifetimeKeys = ['confirmed', 'noDelivery', 'waiting', 'heldOrUnfinished'] as const;
const lifetimes = reactive({ confirmed: { pressureHours: 0, ordinaryDays: 0 }, noDelivery: { pressureHours: 0, ordinaryDays: 0 }, waiting: { pressureHours: 0, ordinaryDays: 0 }, heldOrUnfinished: { pressureHours: 0, ordinaryDays: 0 } });
const lifetimeNames = { confirmed: 'All intended deliveries confirmed', noDelivery: 'Explicit no delivery intended', waiting: 'Waiting or unmatched', heldOrUnfinished: 'Held or unfinished delivery' };

const acknowledge = ref(false);
const busy = ref(false);
const refreshing = ref(false);
const replacingDraft = ref(false);
const stale = ref(false);
const policyChanged = ref(false);
const feedback = ref('');
const historyError = ref('');
let sequence = 0;
let disposed = false;
let loadController: AbortController | undefined;
let historyController: AbortController | undefined;
let reviewController: AbortController | undefined;
function cancelLoad() { loadController?.abort(); loadController = undefined; }
function cancelHistory() { historyController?.abort(); historyController = undefined; }
function cancelReview() { reviewController?.abort(); reviewController = undefined; }
function body() {
    const policy = { ...settings.value?.settings, automaticRemovalEnabled: automatic.value,
        trashRecoveryWindow: durationFromHours(trashHours.value), restoreProtection: durationFromHours(restoreHours.value), galleryMaximum: durationFromHours(galleryDays.value * 24),
    };
    for (const key of lifetimeKeys) policy[key] = { pressureAge: durationFromHours(lifetimes[key].pressureHours), ordinaryAge: durationFromHours(lifetimes[key].ordinaryDays * 24) };
    const cameraUploads = cameraPreferenceChanges.value;
    return { expectedSettingsRevision: settings.value?.settings?.revision, expectedQuotaRevision: settings.value?.quota?.revision,
        ...(Object.keys(cameraUploads).length ? { cameraUploads: { ...cameraUploads, preferredValues: true } } : {}),
        previewCache: { cacheMode: cacheMode.value, memoryCacheBytes: memoryBytes.value, ...profileDraft },
        settings: policy, quota: { ...settings.value?.quota, quotaBytes: quotaBytes.value, highWatermarkBytes: highWatermarkBytes.value,
            recoveryTargetBytes: Math.round(recoveryGiB.value * GiB), isActive: quotaActive.value } };
}
const positive = (value: number) => Number.isFinite(value) && value > 0;
function quotaValidationError() {
    const allocation = workspaceAllocationBytes.value;
    if (allocation !== undefined && !quotaActive.value) return 'A storage limit is required for this workspace.';
    if (allocation !== undefined && Math.round(quotaGiB.value * 1024 ** 3) > allocation) {
        return 'The storage limit cannot exceed this workspace’s assigned allocation.';
    }
    const [limit, high, recovery] = [quotaGiB.value, highGiB.value, recoveryGiB.value] as const;
    if ([limit, high, recovery].every(positive) && recovery < high && high <= limit) return '';
    return 'Use a positive cleanup target below the cleanup starting point, and keep both within the storage limit.';
}
function cameraValidationError() {
    const limits = cameraLimits.value;
    if (!limits || !cameraBudgetChanged.value || limits.required <= limits.budget) return '';
    return automatic.value
        ? 'Reduce the upload start size or simultaneous uploads, lower the cleanup starting point, or raise the storage limit.'
        : 'Reduce the upload start size or simultaneous uploads, or raise the storage limit.';
}
const validationErrors = computed(() => ({
    quota: quotaValidationError(),
    camera: cameraValidationError(),
    automatic: automatic.value && !quotaActive.value ? 'Enable a storage limit before allowing automatic cleanup.' : '',
    trash: positive(trashHours.value) ? '' : 'Trash recovery must be greater than zero hours.',
    restore: positive(restoreHours.value) ? '' : 'Restore protection must be greater than zero hours.',
    gallery: positive(galleryDays.value) ? '' : 'Maximum gallery protection must be greater than zero days.',
    memory: memoryValidationError(),
    lifetimes: Object.fromEntries(lifetimeKeys.map(key => [key, positive(lifetimes[key].pressureHours) && positive(lifetimes[key].ordinaryDays) && lifetimes[key].pressureHours <= lifetimes[key].ordinaryDays * 24 ? '' : 'Both cleanup ages must be greater than zero. Space-saving cleanup must be no later than regular cleanup.'])) as Record<typeof lifetimeKeys[number], string>,
}));
const cameraBudgetError = computed(() => validationErrors.value.quota ? '' : validationErrors.value.camera);
const valid = computed(() => !validationErrors.value.quota && !validationErrors.value.camera && !validationErrors.value.automatic && !validationErrors.value.trash && !validationErrors.value.restore && !validationErrors.value.gallery && !validationErrors.value.memory && lifetimeKeys.every(key => !validationErrors.value.lifetimes[key]));
const impactBlocked = computed(() => !impact.value || automatic.value && impact.value.complete !== true
    || (impact.value.impactAcknowledgementRequired === true || impact.value.quotaActivationAcknowledgementRequired === true || automatic.value && settings.value?.settings?.automaticRemovalEnabled !== true)
    && (!acknowledge.value || impact.value.complete !== true && !(impact.value.quotaActivationAcknowledgementRequired === true && !automatic.value)));
const changes = computed(() => {
    if (!valid.value || !baseline.value) return [];
    const request = reviewDraft.value ?? body();
    const saved = settings.value?.cameraUploads;
    const selections = request.cameraUploads;
    const cameraUploads = cameraLimits.value ? {
        ...cameraLimits.value,
        preferredMaximumUploadBytes: selections?.maximumUploadBytes ?? saved?.preferredMaximumUploadBytes ?? saved?.maximumUploadBytes,
        preferredMaximumConcurrentTransfers: selections?.maximumConcurrentTransfers ?? saved?.preferredMaximumConcurrentTransfers ?? saved?.maximumConcurrentTransfers,
        preferredInitialUploadBytes: selections?.initialUploadBytes ?? saved?.preferredInitialUploadBytes ?? saved?.initialUploadBytes,
    } : undefined;
    return settingsChanges(baseline.value, { ...request, cameraUploads,
        previewCache: { ...request.previewCache, gridSize: request.previewCache.gridSize ?? deployedSize('gridSize'),
            detailSize: request.previewCache.detailSize ?? deployedSize('detailSize') } });
});
const effects = computed(() => [...new Set(changes.value.map(change => change.effect))]);
const hasChanges = computed(() => changes.value.length > 0);
function displaySetting(value: unknown, format: SettingFormat) {
    if (value === null || value === undefined) return 'Not set';
    switch (format) {
        case 'boolean': return value ? 'On' : 'Off';
        case 'bytes': return formatFileSize(Number(value));
        case 'camera-bytes': return formatFileSize(Number(value), 3);
        case 'preview-bytes': return previewMemorySize(Number(value));
        case 'preview-size': {
            const size = readSize(value as Partial<PreviewSize>);
            return size ? pixelSize(size) : 'Not confirmed';
        }
        case 'count': return typeof value === 'number' && Number.isInteger(value) ? value.toLocaleString('en') : 'Not confirmed';
        case 'cache': return value === 'Memory' ? 'Memory only' : 'Disk';
        case 'duration': break;
    }
    const hours = typeof value === 'string' ? durationHours(value) : undefined;
    if (hours === undefined) return 'Not confirmed';
    return hours >= 24 && hours % 24 === 0 ? `${hours / 24} days` : `${hours} hours`;
}
function invalidateReview() {
    reviewSequence++; cancelReview(); reviewing.value = false; impact.value = undefined; reviewDraft.value = undefined; acknowledge.value = false; stage.value = 'editing';
}
async function backToEditing() {
    invalidateReview(); await nextTick();
    window.scrollTo?.(0, editorScroll);
    (editorFocus?.isConnected ? editorFocus : reviewTrigger.value)?.focus({ preventScroll: true });
}
function freezeDraft(value: ReturnType<typeof body>) {
    for (const item of Object.values(value)) if (item && typeof item === 'object') {
        for (const nested of Object.values(item)) if (nested && typeof nested === 'object') Object.freeze(nested);
        Object.freeze(item);
    }
    return Object.freeze(value);
}
watch([quotaGiB, highGiB, recoveryGiB, automatic, quotaActive, cacheMode, memoryBytes, profileDraft, trashHours, restoreHours, galleryDays, lifetimes, cameraDraft], () => { invalidateReview(); emit('dirty', !valid.value || !baseline.value || hasChanges.value); }, { deep: true });
function applySavedSettings(saved: Settings, initial: boolean) {
    const previous = settings.value;
    policyChanged.value = !initial && !!previous && (saved.settings?.revision !== previous.settings?.revision
        || saved.quota?.revision !== previous.quota?.revision || saved.workspaceAllocatedBytes !== previous.workspaceAllocatedBytes
        || saved.cameraUploads?.deploymentMaximumUploadBytes !== previous.cameraUploads?.deploymentMaximumUploadBytes
        || saved.cameraUploads?.deploymentMaximumConcurrentTransfers !== previous.cameraUploads?.deploymentMaximumConcurrentTransfers
        || saved.cameraUploads?.preferredMaximumUploadBytes !== previous.cameraUploads?.preferredMaximumUploadBytes
        || saved.cameraUploads?.preferredMaximumConcurrentTransfers !== previous.cameraUploads?.preferredMaximumConcurrentTransfers
        || saved.cameraUploads?.preferredInitialUploadBytes !== previous.cameraUploads?.preferredInitialUploadBytes
        || saved.serverMemoryCacheCeilingBytes !== previous.serverMemoryCacheCeilingBytes
        || !saved.previewCache?.gridSize && !sameSize(readSize(saved.effectivePreviewCache?.gridSize), readSize(previous.effectivePreviewCache?.gridSize))
        || !saved.previewCache?.detailSize && !sameSize(readSize(saved.effectivePreviewCache?.detailSize), readSize(previous.effectivePreviewCache?.detailSize)));
    if (policyChanged.value) {
        invalidateReview();
        feedback.value = 'Settings changed elsewhere. Your edits are kept. Reload the saved settings before reviewing them.';
    }
    if (!initial && previous) {
        if (!policyChanged.value) settings.value = { ...previous, effectivePreviewCache: saved.effectivePreviewCache,
            restartRequired: saved.restartRequired };
        return false;
    }

    settings.value = saved;
    cacheMode.value = saved.previewCache?.cacheMode === 'Memory' ? 'Memory' : 'Disk';
    memoryBytes.value = savedMemoryBytes.value;
    profileDraft.gridSize = readSize(saved.previewCache?.gridSize);
    profileDraft.detailSize = readSize(saved.previewCache?.detailSize);
    quotaGiB.value = (saved.quota?.quotaBytes ?? 0) / 1024 ** 3;
    highGiB.value = (saved.quota?.highWatermarkBytes ?? 0) / 1024 ** 3;
    recoveryGiB.value = (saved.quota?.recoveryTargetBytes ?? 0) / 1024 ** 3;
    const savedQuotaActive = saved.quota?.isActive === true;
    quotaActive.value = savedQuotaActive || saved.workspaceAllocatedBytes != null;
    const camera = saved.cameraUploads;
    cameraDraft.value = camera?.maximumUploadBytes && camera.maximumConcurrentTransfers != null && camera.initialUploadBytes
        ? { maximumUploadBytes: camera.preferredMaximumUploadBytes ?? camera.maximumUploadBytes,
            maximumConcurrentTransfers: camera.preferredMaximumConcurrentTransfers ?? camera.maximumConcurrentTransfers,
            initialUploadBytes: camera.preferredInitialUploadBytes ?? camera.initialUploadBytes }
        : undefined;
    automatic.value = saved.settings?.automaticRemovalEnabled === true;
    trashHours.value = durationHours(saved.settings?.trashRecoveryWindow) ?? 0;
    restoreHours.value = durationHours(saved.settings?.restoreProtection) ?? 0;
    galleryDays.value = (durationHours(saved.settings?.galleryMaximum) ?? 0) / 24;
    for (const key of lifetimeKeys) {
        lifetimes[key].pressureHours = durationHours(saved.settings?.[key]?.pressureAge) ?? 0;
        lifetimes[key].ordinaryDays = (durationHours(saved.settings?.[key]?.ordinaryAge) ?? 0) / 24;
    }
    baseline.value = {
        settings: { ...saved.settings, automaticRemovalEnabled: automatic.value },
        quota: { ...saved.quota, isActive: savedQuotaActive },
        cameraUploads: saved.cameraUploads,
        previewCache: { cacheMode: cacheMode.value, memoryCacheBytes: memoryBytes.value,
            gridSize: profileDraft.gridSize ?? deployedSize('gridSize'), detailSize: profileDraft.detailSize ?? deployedSize('detailSize') },
    };
    return true;
}
function applyRefreshFeedback(saved: boolean, snapshot: boolean, clearFeedbackOnSuccess: boolean) {
    stale.value = !saved || !snapshot;
    if (!saved && !snapshot) {
        feedback.value = 'We could not check storage or saved settings. Your edits are kept. Refresh before saving.';
    } else if (!saved) {
        feedback.value = 'Capacity refreshed, but saved settings could not be checked. Refresh saved settings before saving.';
    } else if (!snapshot) {
        feedback.value = 'We could not check storage. Your edits are kept. Refresh before saving.';
    } else if (clearFeedbackOnSuccess && !policyChanged.value) {
        feedback.value = '';
    }
}
function refreshReadValue<T>(read: PromiseSettledResult<T>) {
    if (read.status === 'fulfilled') return read.value;
    handleFailure(read.reason);
}
function applyRefreshFailure(failure: unknown, isCurrentLoad: () => boolean) {
    if (!isCurrentLoad()) return;
    handleFailure(failure);
    if (!isCurrentLoad()) return;
    stale.value = true;
    feedback.value = 'We could not check storage. Your edits are kept. Refresh before saving.';
}
async function load(initial = false, clearFeedbackOnSuccess = true) {
    if (initial) invalidateReview();
    replacingDraft.value = initial;
    cancelLoad();
    const access = accessGeneration(), request = ++sequence, controller = new AbortController(); loadController = controller; busy.value = true; refreshing.value = true;
    const isCurrentLoad = () => !disposed && !controller.signal.aborted && access === accessGeneration() && request === sequence;
    try {
        const options = { options: [cancellable(controller.signal)] };
        const [settingsRead, capacityRead] = await Promise.allSettled([api.management.retention.settings.get(options), api.management.retention.capacity.get(options)]);
        if (!isCurrentLoad()) return;
        const saved = refreshReadValue(settingsRead);
        if (!isCurrentLoad()) return;
        const snapshot = refreshReadValue(capacityRead);
        if (!isCurrentLoad()) return;
        if (snapshot) capacity.value = snapshot;
        if (saved && applySavedSettings(saved, initial)) {
            await nextTick();
            if (!isCurrentLoad()) return;
            emit('dirty', false);
        }
        if (!isCurrentLoad()) return;
        applyRefreshFeedback(!!saved, !!snapshot, clearFeedbackOnSuccess);
        await loadHistory();
    } catch (failure) {
        applyRefreshFailure(failure, isCurrentLoad);
    } finally {
        if (loadController === controller) loadController = undefined;
        if (request === sequence) {
            busy.value = false;
            refreshing.value = false;
            replacingDraft.value = false;
        }
    }
}
async function loadHistory(next = false) {
    cancelHistory();
    const access = accessGeneration(), request = ++historySequence, controller = new AbortController(); historyController = controller; historyError.value = '';
    try {
        const result = await api.management.retention.history.get({ queryParameters: { pageSize: 30, cursor: next ? history.value?.nextCursor ?? undefined : undefined }, options: [cancellable(controller.signal)] });
        if (controller.signal.aborted || access !== accessGeneration() || disposed || request !== historySequence) return;
        if (!result) throw new Error('History unavailable');
        history.value = next ? { ...result, items: [...(history.value?.items ?? []), ...(result.items ?? [])] } : result;
    } catch (failure) { if (!controller.signal.aborted && access === accessGeneration() && !disposed && request === historySequence) { handleFailure(failure); historyError.value = 'Cleanup history could not be loaded. Retry to check again.'; } }
    finally { if (historyController === controller) historyController = undefined; }
}
async function preview() {
    if (!valid.value || !hasChanges.value || busy.value || reviewing.value || stale.value || policyChanged.value || !props.online) return;
    cancelReview();
    const access = accessGeneration(), request = ++reviewSequence, controller = new AbortController(); reviewController = controller;
    const snapshot = freezeDraft(body());
    editorScroll = window.scrollY ?? 0;
    editorFocus = typeof document !== 'undefined' ? document.activeElement as HTMLElement : undefined;
    reviewDraft.value = snapshot; impact.value = undefined; acknowledge.value = false; reviewing.value = true; stage.value = 'review'; feedback.value = '';
    await nextTick(); reviewHeading.value?.focus();
    try {
        const result = await api.management.retention.settings.preview.post(snapshot, { options: [cancellable(controller.signal)] });
        if (disposed || controller.signal.aborted || access !== accessGeneration() || request !== reviewSequence) return;
        if (!result) throw new Error('Impact unavailable');
        impact.value = result;
    } catch (failure) {
        if (!controller.signal.aborted && !disposed && access === accessGeneration() && request === reviewSequence) { handleFailure(failure); feedback.value = 'We could not review these changes. Return to editing and try again.'; }
    } finally {
        if (reviewController === controller) reviewController = undefined;
        if (request === reviewSequence) reviewing.value = false;
    }
}
async function save() {
    if (impactBlocked.value || !reviewDraft.value || !valid.value || busy.value || reviewing.value || stale.value || policyChanged.value || !props.online) return;
    const access = accessGeneration(), request = ++reviewSequence;
    const reviewed = reviewDraft.value;
    busy.value = true;
    try {
        const result = await api.management.retention.settings.put({ ...reviewed, acknowledgeImpact: acknowledge.value });
        if (disposed || access !== accessGeneration() || request !== reviewSequence) return;
        if (!result?.succeeded) throw new Error('Policy save not confirmed');
        feedback.value = 'Settings saved. Freed space appears after files have actually been removed.';
        await load(true, false);
    } catch (failure) {
        if (!disposed && access === accessGeneration() && request === reviewSequence) { const status = handleFailure(failure); invalidateReview(); stale.value = true; feedback.value = status === 409 ? 'Settings changed elsewhere. Reload saved settings, then review your changes again.' : 'We could not confirm the save. Refresh saved settings before trying again.'; }
    } finally { if (!disposed && access === accessGeneration()) busy.value = false; }
}
onMounted(() => void load(true));
watch(() => props.generation, () => {
    if (!replacingDraft.value && (loadController || !busy.value && !reviewing.value)) void load();
});
const stopOnAccessLost = onAccessLost(() => { sequence++; historySequence++; cancelLoad(); cancelHistory(); invalidateReview(); busy.value = false; refreshing.value = false; replacingDraft.value = false; baseline.value = undefined; settings.value = undefined; cameraDraft.value = undefined; capacity.value = undefined; history.value = undefined; impact.value = undefined; feedback.value = ''; });
onUnmounted(() => { disposed = true; sequence++; historySequence++; cancelLoad(); cancelHistory(); invalidateReview(); stopOnAccessLost(); });
</script>

<template>
    <section class="storage-settings storage-redesign" aria-label="Storage policy and capacity">
        <p v-if="feedback" class="notice" role="status">{{ feedback }}</p>
        <template v-if="stage === 'editing'">
            <div v-if="!capacity && busy" class="capacity-skeleton" aria-busy="true" role="status">Checking storage capacity…</div>
            <StorageCapacity v-else :snapshot="capacity" :quota-active="capacityQuotaActive" :stale="stale || !online"><template #action><button :disabled="busy || !online" :aria-busy="refreshing" @click="load()"><UIcon name="i-lucide-refresh-cw" />{{ refreshing ? 'Refreshing…' : 'Refresh capacity' }}</button></template></StorageCapacity>
            <p v-if="!settings && !busy" class="notice">Saved settings are unavailable. Refresh capacity to check them; Workspace preferences remain available.</p>
            <form v-if="settings" class="storage-editor" @submit.prevent="preview">
                <section class="storage-policy-section" aria-labelledby="storage-limit-heading">
                    <div class="storage-section-top"><h3 id="storage-limit-heading">Storage limit and cleanup</h3><button type="button" :disabled="busy || !online" @click="load(true)">Reload saved settings</button></div>
                    <p class="muted">The storage limit controls new uploads. Automatic cleanup moves eligible photographs to recoverable Trash.</p>
                    <p v-if="workspaceAllocationBytes !== undefined" class="muted">This workspace is allocated {{ formatFileSize(workspaceAllocationBytes) }} for storage. Its storage limit must stay within this allocation.</p>
                    <label class="settings-checkbox"><span><input v-model="quotaActive" type="checkbox" :disabled="busy || workspaceAllocationBytes !== undefined" /> Use a storage limit for new photographs<span v-if="workspaceAllocationBytes !== undefined"> · required for this workspace</span></span></label>
                    <div class="storage-field-grid">
                        <label>Storage limit (GiB)<input v-model.number="quotaGiB" type="number" min="0" :max="workspaceAllocationGiB" step="any" required :disabled="busy" :aria-invalid="!!validationErrors.quota" :aria-describedby="validationErrors.quota ? 'retention-quota-error' : undefined" /></label>
                        <label>Start cleanup above (GiB)<input v-model.number="highGiB" type="number" min="0" step="any" required :disabled="busy" :aria-invalid="!!validationErrors.quota" :aria-describedby="validationErrors.quota ? 'retention-quota-error' : undefined" /></label>
                        <label>Cleanup target (GiB)<input v-model.number="recoveryGiB" type="number" min="0" step="any" required :disabled="busy" :aria-invalid="!!validationErrors.quota" :aria-describedby="validationErrors.quota ? 'retention-quota-error' : undefined" /></label>
                    </div>
                    <p v-if="validationErrors.quota" id="retention-quota-error" class="field-error">{{ validationErrors.quota }}</p>
                    <label class="settings-checkbox"><span><input v-model="automatic" type="checkbox" :disabled="busy || !automatic && (!settings.quota?.isActive || capacity?.unknownAccounting !== false)" :aria-invalid="!!validationErrors.automatic" :aria-describedby="validationErrors.automatic ? 'retention-automatic-error' : 'retention-cleanup-hint'" /> Allow automatic cleanup</span></label>
                    <p id="retention-cleanup-hint" class="muted">{{ !settings.quota?.isActive ? 'Save a storage limit with cleanup off first. Enable cleanup after storage accounting is confirmed.' : capacity?.unknownAccounting !== false ? 'Cleanup can be enabled after storage usage is confirmed.' : 'Protected originals remain protected. Moving to Trash does not free space until physical removal finishes.' }}</p>
                    <p v-if="validationErrors.automatic" id="retention-automatic-error" class="field-error">{{ validationErrors.automatic }}</p>
                    <details class="section-disclosure settings-advanced"><summary><UIcon name="i-lucide-chevron-right" class="disclosure-chevron" aria-hidden="true" />Cleanup ages<span v-if="lifetimeKeys.some(key => !!validationErrors.lifetimes[key])" class="validation-cue"> · check values</span></summary>
                        <p class="muted">Space-saving cleanup applies under storage pressure; regular cleanup applies after the ordinary age. Existing photographs retain their schedules.</p>
                        <fieldset v-for="key in lifetimeKeys" :key="key" class="cleanup-age-group"><legend>{{ lifetimeNames[key] }}</legend><div class="storage-field-grid storage-two-fields"><label>Space-saving cleanup after (hours)<input v-model.number="lifetimes[key].pressureHours" type="number" min="0" step="any" required :disabled="busy" :aria-invalid="!!validationErrors.lifetimes[key]" :aria-describedby="validationErrors.lifetimes[key] ? `retention-${key}-error` : undefined" /></label><label>Regular cleanup after (days)<input v-model.number="lifetimes[key].ordinaryDays" type="number" min="0" step="any" required :disabled="busy" :aria-invalid="!!validationErrors.lifetimes[key]" :aria-describedby="validationErrors.lifetimes[key] ? `retention-${key}-error` : undefined" /></label></div><p v-if="validationErrors.lifetimes[key]" :id="`retention-${key}-error`" class="field-error">{{ validationErrors.lifetimes[key] }}</p></fieldset>
                    </details>
                </section>
                <section class="storage-policy-section" aria-labelledby="storage-recovery-heading">
                    <h3 id="storage-recovery-heading">Recovery and protection</h3><p class="muted">New durations apply to subsequent actions. Existing recovery and protection commitments stay unchanged.</p>
                    <div class="storage-field-grid">
                        <label>Trash recovery (hours)<input v-model.number="trashHours" type="number" min="0" step="any" required :disabled="busy" :aria-invalid="!!validationErrors.trash" :aria-describedby="validationErrors.trash ? 'retention-trash-error' : undefined" /><span v-if="validationErrors.trash" id="retention-trash-error" class="field-error">{{ validationErrors.trash }}</span></label>
                        <label>Protection after Restore (hours)<input v-model.number="restoreHours" type="number" min="0" step="any" required :disabled="busy" :aria-invalid="!!validationErrors.restore" :aria-describedby="validationErrors.restore ? 'retention-restore-error' : undefined" /><span v-if="validationErrors.restore" id="retention-restore-error" class="field-error">{{ validationErrors.restore }}</span></label>
                        <label>Maximum gallery protection (days)<input v-model.number="galleryDays" type="number" min="0" step="any" required :disabled="busy" :aria-invalid="!!validationErrors.gallery" :aria-describedby="validationErrors.gallery ? 'retention-gallery-error' : undefined" /><span v-if="validationErrors.gallery" id="retention-gallery-error" class="field-error">{{ validationErrors.gallery }}</span></label>
                    </div>
                </section>
                <section v-if="cameraLimits" class="storage-policy-section" aria-labelledby="storage-camera-heading">
                    <h3 id="storage-camera-heading">Camera uploads</h3>
                    <p class="muted" id="camera-upload-slots">All Sources share the upload slots. Each FTP or FTPS endpoint also uses this number to cap open sessions per Source.</p>
                    <div class="storage-field-grid storage-two-fields">
                        <label class="camera-upload-slider">
                            <span class="camera-upload-label">Maximum file size <strong aria-hidden="true">{{ formatFileSize(cameraLimits.maximumUploadBytes, 3) }}</strong></span>
                            <input id="camera-upload-file-size" type="range" min="0" :max="cameraLimits.fileRange.ticks" :value="cameraLimits.fileRange.tick"
                                :aria-valuetext="formatFileSize(cameraLimits.maximumUploadBytes, 3)" aria-describedby="camera-upload-reservation"
                                :disabled="replacingDraft || !online || !!validationErrors.quota || cameraLimits.fileRange.ticks === 0" @input="selectCameraSize('maximumUploadBytes', $event)" />
                        </label>
                        <label class="camera-upload-slider">
                            <span class="camera-upload-label">Simultaneous uploads <strong aria-hidden="true">{{ cameraLimits.maximumConcurrentTransfers }}</strong></span>
                            <input id="camera-upload-slot-count" type="range" :min="cameraLimits.slotCeiling ? 1 : 0" :max="cameraLimits.slotCeiling" :value="cameraLimits.maximumConcurrentTransfers"
                                :aria-describedby="cameraBudgetError ? 'camera-upload-slots camera-upload-edge-ceiling camera-upload-reservation camera-upload-budget-error' : 'camera-upload-slots camera-upload-edge-ceiling camera-upload-reservation'"
                                :disabled="replacingDraft || !online || !!validationErrors.quota || cameraLimits.slotCeiling <= 1" @input="selectUploadSlots" />
                        </label>
                        <label class="camera-upload-slider camera-upload-start-slider">
                            <span class="camera-upload-label">Upload start size <strong aria-hidden="true">{{ formatFileSize(cameraLimits.initialUploadBytes, 3) }}</strong></span>
                            <input id="camera-upload-start-size" type="range" min="0" :max="cameraLimits.initialRange.ticks" :value="cameraLimits.initialRange.tick"
                                :aria-valuetext="formatFileSize(cameraLimits.initialUploadBytes, 3)" aria-describedby="camera-upload-start-hint camera-upload-reservation"
                                :disabled="replacingDraft || !online || !!validationErrors.quota || cameraLimits.initialRange.ticks === 0" @input="selectCameraSize('initialUploadBytes', $event)" />
                        </label>
                    </div>
                    <div class="camera-upload-guidance">
                        <p v-if="cameraLimits.canRestoreFileSize"><button type="button" :disabled="replacingDraft || !online" @click="restoreSavedFileSize">Restore saved file size</button></p>
                        <p id="camera-upload-start-hint" class="muted">Choose the typical largest file size of standard shots across all cameras in this workspace. A smaller start size allows more simultaneous uploads.</p>
                        <output id="camera-upload-reservation" for="camera-upload-file-size camera-upload-slot-count camera-upload-start-size" class="block muted">
                            Each upload starts with a {{ formatFileSize(cameraLimits.initialUploadBytes, 3) }} reservation and can grow as space is available.
                            {{ cameraLimits.preferredSlots }} uploads need {{ formatFileSize(cameraLimits.required, 3) }} to start.
                            {{ formatFileSize(cameraLimits.budget, 3) }} is available in the starting reservation budget
                            {{ automatic ? 'between the cleanup starting point and the storage limit.' : 'under the storage limit.' }}
                        </output>
                        <p v-if="cameraLimits.slotCeiling === 0" class="muted">0 of {{ cameraLimits.preferredSlots }} preferred uploads fit. New camera uploads are paused until the budget can fit one starting reservation.</p>
                        <p v-else-if="cameraLimits.preferredSlots > cameraLimits.slotCeiling" class="muted">
                            {{ cameraLimits.maximumConcurrentTransfers }} of {{ cameraLimits.preferredSlots }} preferred uploads fit.
                            <button type="button" :disabled="replacingDraft || !online || !!validationErrors.quota" @click="useAvailableUploadSlots">Use {{ cameraLimits.slotCeiling }} upload slots</button>
                        </p>
                        <output id="camera-upload-budget-error" class="field-error" :class="{ 'sr-only': !cameraBudgetError }">{{ cameraBudgetError }}</output>
                        <p id="camera-upload-edge-ceiling" class="muted">Installation connection limit: {{ cameraLimits.edgeCeiling }} uploads. An operator can raise this limit up to 128 at deployment time. Changing it requires an instance restart.</p>
                    </div>
                </section>
                <section class="storage-policy-section" aria-labelledby="storage-preview-heading">
                    <h3 id="storage-preview-heading">Preview storage</h3><p class="muted">Changes take effect after a server restart. Choosing Memory does not remove existing disk previews.</p>
                    <div class="storage-field-grid storage-two-fields">
                        <label>Preview storage<select v-model="cacheMode" :disabled="busy"><option value="Disk">Disk</option><option value="Memory">Memory only</option></select></label>
                        <label class="camera-upload-slider">
                            <span class="camera-upload-label">Memory budget <strong aria-hidden="true">{{ previewMemorySize(memoryBytes) }}</strong></span>
                            <input id="preview-memory-budget" type="range" min="0" :max="memoryRange.ticks" :value="memoryRange.tick"
                                :aria-valuetext="previewMemorySize(memorySelection)" :aria-invalid="!!validationErrors.memory"
                                :aria-describedby="memoryBytes > memoryCeiling ? 'preview-memory-limit preview-memory-conflict' : 'preview-memory-limit'"
                                :disabled="busy || !online || !!validationErrors.quota || memoryRange.ticks === 0" @input="selectMemoryBudget" />
                        </label>
                    </div>
                    <p id="preview-memory-limit" class="muted">Available memory budget up to {{ previewMemorySize(memoryCeiling) }}.</p>
                    <p v-if="memoryBytes > memoryCeiling" id="preview-memory-conflict" :class="validationErrors.memory ? 'field-error' : 'muted'">
                        Current memory budget {{ previewMemorySize(memoryBytes) }} exceeds the available limit.
                        {{ validationErrors.memory || 'Disk mode keeps this saved value until you change it.' }}
                    </p>
                    <button v-if="memoryBytes > memoryCeiling && memoryCeiling > 0 && !validationErrors.quota" type="button" :disabled="busy || !online" @click="memoryBytes = memoryCeiling">Use available memory budget</button>
                    <div class="storage-field-grid storage-two-fields">
                        <label v-for="range in profileRanges" :key="range.profile" class="camera-upload-slider">
                            <span class="camera-upload-label">{{ range.label }} <strong aria-hidden="true">{{ range.valueText }}</strong></span>
                            <input type="range" min="0" :max="range.options.length - 1" :value="range.index" :aria-valuetext="range.valueText"
                                :disabled="busy || !online" @input="selectProfileSize(range, $event)" />
                        </label>
                    </div>
                    <p v-if="settings.effectivePreviewCache" class="storage-running">
                        Running <strong>{{ settings.effectivePreviewCache.cacheMode === 'Memory' ? 'Memory only' : 'Disk' }}</strong>
                        · {{ previewMemorySize(settings.effectivePreviewCache.memoryCacheBytes) }} memory budget
                        · Grid {{ pixelSize(deployedSize('gridSize')) }} · Detail {{ pixelSize(deployedSize('detailSize')) }}.
                        <span v-if="settings.restartRequired"> Saved changes need a restart.</span>
                    </p>
                    <p v-if="cacheMode === 'Memory'" class="muted">Memory previews can disappear on restart or when space is needed. System paging and crash dumps remain an operator consideration; previews never authorize deletion of originals.</p>
                </section>
                <div class="storage-editor-actions"><span class="muted">{{ !hasChanges && valid ? 'No changes to review.' : 'Shared settings · review before saving' }}</span><button ref="reviewTrigger" type="submit" class="primary" :disabled="busy || stale || policyChanged || !online || !valid || !hasChanges">Review changes<UIcon name="i-lucide-arrow-right" /></button></div>
            </form>
            <div class="storage-secondary">
                <details class="section-disclosure settings-advanced cleanup-history"><summary><UIcon name="i-lucide-chevron-right" class="disclosure-chevron" aria-hidden="true" />Cleanup history</summary><p class="muted">Completed delivery attempts are retained for {{ settings?.settings?.completedAttemptHistoryDays ?? 'the configured number of' }} days; pressure history for {{ settings?.settings?.completedPressureHistoryDays ?? 'the configured number of' }} days.</p><p v-if="historyError" class="notice" role="alert">{{ historyError }} <button @click="loadHistory()">Retry history</button></p><p v-if="history?.hasGap" class="notice">Some history has expired or could not be loaded. Missing history does not mean nothing happened.</p><p v-if="history && !history.items?.length" class="muted">No saved cleanup events.</p><article v-for="event in history?.items" :key="event.eventId ?? undefined" class="cleanup-history-event"><h4>{{ historyStatus(event.kind) }}</h4><p>{{ event.committedAt?.toLocaleString() }} · {{ historyStatus(event.state) }}</p><dl class="capacity-values"><dt>Planned reclamation</dt><dd>{{ formatFileSize(event.plannedReclamationBytes) }}</dd><dt>Physically purged</dt><dd>{{ formatFileSize(event.purgedBytes) }}</dd></dl><p v-for="blocker in event.blockers" :key="blocker">{{ storageMessage(blocker) }}</p><details class="section-disclosure"><summary><UIcon name="i-lucide-chevron-right" class="disclosure-chevron" aria-hidden="true" />Details</summary><p>{{ event.kind }} · {{ event.state }}</p><ul><li v-for="blocker in event.blockers" :key="blocker">{{ blocker }}</li></ul></details></article><button v-if="history?.nextCursor" :disabled="busy || !online" @click="loadHistory(true)">Older cleanup history</button></details>
                <PrivacyErasurePanel :online="online" :generation="generation" />
            </div>
        </template>
        <section v-else class="storage-review" aria-labelledby="storage-review-heading">
            <button class="storage-back" :disabled="busy" @click="backToEditing"><UIcon name="i-lucide-arrow-left" />Back to editing</button>
            <h3 id="storage-review-heading" ref="reviewHeading" tabindex="-1">Review storage changes</h3><p class="muted">Only the changes below will be saved. Current usage remains separate from your proposed limit.</p>
            <dl class="storage-change-list"><div v-for="change in changes" :key="change.path"><dt>{{ change.label }}</dt><dd><span class="change-before"><span class="sr-only">Previous: </span>{{ displaySetting(change.before, change.format) }}</span><UIcon name="i-lucide-arrow-right" /><strong><span class="sr-only">Proposed: </span>{{ displaySetting(change.after, change.format) }}</strong></dd></div></dl>
            <section class="storage-review-effects" aria-labelledby="storage-effects-heading"><h4 id="storage-effects-heading">What changes</h4><ul><li v-for="effect in effects" :key="effect">{{ effect }}</li></ul></section>
            <p v-if="reviewing" class="notice" role="status" aria-busy="true">Checking current usage, protection and cleanup eligibility…</p>
            <template v-if="impact">
                <section class="storage-review-estimates" aria-labelledby="storage-estimates-heading"><h4 id="storage-estimates-heading">Current impact estimate</h4><p v-if="impact.asOf" class="muted">Observed {{ impact.asOf.toLocaleString() }}</p>
                    <dl class="capacity-values"><dt>Eligible now</dt><dd>{{ estimates.eligibleCaptureCount == null ? 'Not yet known' : `${estimates.eligibleCaptureCount} photographs` }}</dd><dt>Planned movement to Trash</dt><dd>{{ estimates.plannedTrashCaptureCount == null ? 'Not yet known' : `${estimates.plannedTrashCaptureCount} photographs` }}</dd><dt>Planned reclamation</dt><dd>{{ estimates.plannedBytes == null ? 'Not yet known' : formatFileSize(estimates.plannedBytes) }} · physical removal still required</dd><dt>Current usage / reserved</dt><dd>{{ impact.accountingKnown ? `${formatFileSize(impact.usedBytes)} / ${formatFileSize(impact.reservedBytes)}` : 'Not confirmed' }}</dd><dt>Allowance after proposed limit</dt><dd>{{ impact.proposedQuotaHeadroomBytes == null ? reviewDraft?.quota.isActive ? 'Not confirmed' : 'No active limit proposed' : impact.proposedQuotaHeadroomBytes < 0 ? `${formatFileSize(Math.abs(impact.proposedQuotaHeadroomBytes))} above proposed limit` : formatFileSize(impact.proposedQuotaHeadroomBytes) }}</dd><dt>Protected usage</dt><dd>{{ formatFileSize(impact.protectedBytes) }} · overlapping usage, not additional space</dd></dl>
                    <p>Moving photographs to Trash does not immediately release space. Planned reclamation is an estimate, not space already freed.</p>
                    <p v-if="reviewDraft?.quota.isActive && impact.proposedQuotaHeadroomBytes != null && impact.proposedQuotaHeadroomBytes <= 0" class="notice">The proposed limit leaves no upload allowance after current usage and reservations. New uploads can pause after saving.</p>
                    <p v-if="impact.overQuota || impact.admissionBlocked" class="notice">The current saved configuration is already over quota or pausing uploads. The proposed-limit comparison above is separate.</p>
                    <p v-if="impact.complete !== true" class="notice">The estimate is incomplete. Unknown values are not zero; automatic cleanup cannot be enabled from an incomplete review.</p>
                    <ul class="storage-review-warnings"><li v-for="warning in (impact.warnings ?? []).filter(warning => warning !== 'existing-assets-retain-policy-revision')" :key="warning">{{ storageMessage(warning) }}</li></ul>
                    <details class="section-disclosure settings-advanced" v-if="impact.warnings?.length"><summary><UIcon name="i-lucide-chevron-right" class="disclosure-chevron" aria-hidden="true" />Review details</summary><ul><li v-for="warning in impact.warnings" :key="warning">{{ warning }}</li></ul></details>
                </section>
                <div class="storage-save-consequences">
                    <p v-if="impact.quotaActivationAcknowledgementRequired && impact.complete !== true && !automatic">Enabling a limit includes existing photographs. Some usage is unknown, so uploads may stay paused while accounting is checked. Automatic cleanup stays off.</p>
                    <label v-if="(impact.impactAcknowledgementRequired || impact.quotaActivationAcknowledgementRequired) && (impact.complete === true || impact.quotaActivationAcknowledgementRequired && !automatic)" class="settings-checkbox"><span><input v-model="acknowledge" type="checkbox" :disabled="busy" />I understand the effects on existing photographs and new uploads.</span></label>
                    <button class="primary" :disabled="busy || reviewing || stale || policyChanged || !valid || !online || impactBlocked" @click="save">{{ busy ? 'Saving settings…' : 'Save settings' }}</button>
                </div>
            </template>
        </section>
    </section>
</template>
