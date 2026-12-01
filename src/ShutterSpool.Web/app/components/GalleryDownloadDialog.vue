<script setup lang="ts">
import type { CaptureDetailResponse } from '../api/models';
import { api, cancellable, handleFailure, requestGalleryDownload } from '../lib/api';
import { checkFallbackLength, DownloadChoice, downloadName, fallbackDownload, saveDownload } from '../lib/gallery-download';
import { onAccessLost } from '../lib/session';

type Photograph = { id: string; name: string; detail?: CaptureDetailResponse };
type DownloadFile = { capture: Photograph; choice: DownloadChoice; label: string; assetId?: string };
type State = 'pending' | 'checking' | 'ready' | 'saving' | 'handoff' | 'saved' | 'handed' | 'failed' | 'cancelled';
type Transfer = DownloadFile & { state: State; name?: string; error?: string };
type SavePicker = (options: { suggestedName: string }) => Promise<Pick<FileSystemFileHandle, 'createWritable'>>;

const props = defineProps<{ captures: Photograph[]; mayChooseOriginals: boolean; online: boolean }>();
const emit = defineEmits<{ close: [] }>();
const dialog = useTemplateRef('dialog');
const downloadTarget = useTemplateRef('download-target');
const queueTitle = useTemplateRef('queue-title');
const nextAction = useTemplateRef('next-action');
const variantTitle = useTemplateRef('variant-title');
const variantAction = useTemplateRef('variant-action');
const single = props.captures.length === 1 ? props.captures[0] : undefined;
const details = reactive<Record<string, CaptureDetailResponse | null>>(single?.detail ? { [single.id]: single.detail } : {});
const reading = ref<string>();
const choosingVariants = ref(false);
const variants = ref<DownloadFile[]>([]);
const queue = ref<Transfer[]>([]);
const recent = ref<Transfer>();
const next = computed(() => queue.value.find(file => file.state === 'pending'));
const current = computed(() => queue.value.find(file => ['checking', 'ready', 'saving', 'handoff'].includes(file.state)));
const running = ref(false);
const statuses: Record<State, string> = {
    pending: 'Waiting', checking: 'Checking availability…', ready: 'Ready to save', saving: 'Receiving file…',
    handoff: 'Ready to hand off', saved: 'Saved', handed: 'Sent to browser', failed: 'Failed', cancelled: 'Cancelled',
};
const jpegChoices = [
    { choice: DownloadChoice.DefaultJpeg, label: 'Default JPEG', description: 'Up to 2,048 px. Embedded camera and location metadata removed.' },
    { choice: DownloadChoice.HqJpeg, label: 'HQ JPEG', description: 'Up to 4,096 px. Embedded camera and location metadata removed.' },
    { choice: DownloadChoice.OriginalJpeg, label: 'Original JPEG', description: 'Full original. May include camera or location metadata.' },
] as const;
const savePicker = (window as Window & { showSaveFilePicker?: SavePicker }).showSaveFilePicker?.bind(window);
let previousFocus: HTMLElement | null = null;
let detailRequest: AbortController | undefined;
let transferRequest: AbortController | undefined;
let blobUrl: string | undefined;

function available(capture: CaptureDetailResponse, assetId: string) {
    return capture.retention?.availableOriginals?.some(asset => String(asset.assetId) === assetId && asset.state === 'available');
}
const jpegAvailable = computed(() => {
    if (!single) return true;
    const capture = details[single.id];
    return !!capture?.previewAssetId && available(capture, String(capture.previewAssetId));
});

function originalFiles(photograph: Photograph): DownloadFile[] {
    const capture = details[photograph.id];
    if (!capture) return [];
    const assets = (capture.assets ?? []).map(asset => ({ asset, name: asset.displayName || asset.variant || 'Original file' }));
    const counts = new Map<string, number>();
    const positions = new Map<string, number>();
    for (const { name } of assets) counts.set(name, (counts.get(name) ?? 0) + 1);
    return assets.flatMap(({ asset, name }) => {
        const position = (positions.get(name) ?? 0) + 1;
        positions.set(name, position);
        if (!asset.id || !available(capture, String(asset.id))) return [];
        const label = counts.get(name)! > 1 ? `${name} · ${asset.variant || 'Original'} ${position}` : name;
        return [{ capture: photograph, label, choice: DownloadChoice.Asset, assetId: String(asset.id) }];
    });
}

async function readDetails(id: string) {
    if (details[id] || reading.value === id) return;
    detailRequest?.abort();
    const controller = detailRequest = new AbortController();
    reading.value = id;
    try {
        const capture = await api.management.captures.byId(id).get({ options: [cancellable(controller.signal)] });
        controller.signal.throwIfAborted();
        details[id] = capture ?? null;
    } catch (error) {
        if (controller.signal.aborted) return;
        handleFailure(error);
        details[id] = null;
    } finally {
        if (detailRequest === controller) reading.value = undefined;
    }
}

function retryDetails(id: string, event: MouseEvent) {
    const summary = (event.currentTarget as HTMLElement).closest('details')?.querySelector('summary');
    (summary ?? downloadTarget.value)?.focus();
    void readDetails(id);
}

function selectVariant(file: DownloadFile, selected: boolean) {
    variants.value = selected ? [...variants.value, file] : variants.value.filter(item => item.assetId !== file.assetId);
}

function showVariants(show: boolean) {
    choosingVariants.value = show;
    void nextTick(() => (show ? variantTitle.value : variantAction.value)?.focus());
}

function releaseBlob() {
    if (!blobUrl) return;
    URL.revokeObjectURL(blobUrl);
    blobUrl = undefined;
}

function responseError(status: number) {
    switch (status) {
        case 401: case 403: return 'Access to this file is unavailable.';
        case 404: return 'This file is unavailable.';
        case 413: return 'This JPEG exceeds the size limit for sharing copies.';
        case 422: return 'A sharing JPEG could not be made from this file.';
        case 429: return 'Downloads are busy. Wait a moment and retry.';
        case 503: return 'The download service is unavailable. Try again shortly.';
        case 504: return 'The download timed out. Retry the file.';
        default: return 'The file could not be downloaded. Retry the file.';
    }
}

function restoreQueueFocus() {
    void nextTick(() => {
        const focused = document.activeElement;
        const action = nextAction.value;
        if (!dialog.value?.contains(focused) || focused === queueTitle.value)
            (action && !action.disabled ? action : queueTitle.value)?.focus();
    });
}

async function transfer(file: Transfer, state: 'checking' | 'saving', work: (signal: AbortSignal) => Promise<void>) {
    if (running.value || !props.online) return;
    const controller = transferRequest = new AbortController();
    running.value = true;
    recent.value = file;
    file.state = state;
    file.error = undefined;
    restoreQueueFocus();
    try {
        await work(controller.signal);
    } catch (error) {
        if (controller.signal.aborted) file.state = 'cancelled';
        else {
            file.state = 'failed';
            file.error = error instanceof Error && error.constructor === Error ? error.message : responseError(0);
        }
    } finally {
        controller.abort();
        running.value = false;
        transferRequest = undefined;
        restoreQueueFocus();
    }
}

function prepare(file: Transfer) {
    releaseBlob();
    return transfer(file, 'checking', async signal => {
        const response = await requestGalleryDownload(file.capture.id, file.choice, file.assetId, 'HEAD', signal);
        signal.throwIfAborted();
        if (response.status !== 200) throw new Error(responseError(response.status));
        const name = downloadName(response);
        if (!name) throw new Error('The filename was unavailable. Retry the file.');
        if (!savePicker && (file.choice === DownloadChoice.Asset || file.choice === DownloadChoice.OriginalJpeg)) checkFallbackLength(response);
        file.name = name;
        // A slow check can outlast the browser gesture required to open the picker.
        if (!props.online || (savePicker && navigator.userActivation?.isActive === false)) {
            file.state = 'ready';
            return;
        }
        await receive(file, name, signal, true);
    });
}

function begin(files: DownloadFile[]) {
    queue.value = files.map(file => ({ ...file, state: 'pending' }));
    if (next.value) void prepare(next.value);
    void nextTick(() => queueTitle.value?.focus());
}

function chooseJpeg(index: number) {
    const option = jpegChoices[index];
    if (option) begin(props.captures.map(capture => ({ capture, choice: option.choice, label: option.label })));
}

function save(file: Transfer) {
    const name = file.name;
    if (!name) return;
    return transfer(file, 'saving', signal => receive(file, name, signal, false));
}

async function receive(file: Transfer, name: string, signal: AbortSignal, afterCheck: boolean) {
    let handle;
    if (savePicker) {
        try {
            handle = await savePicker({ suggestedName: name });
        } catch (error) {
            signal.throwIfAborted();
            if (error instanceof DOMException && (error.name === 'AbortError' || (afterCheck && error.name === 'SecurityError'))) {
                file.state = 'ready';
                return;
            }
            throw error;
        }
    }

    signal.throwIfAborted();
    file.state = 'saving';
    const response = await requestGalleryDownload(file.capture.id, file.choice, file.assetId, 'GET', signal);
    if (response.status !== 200) throw new Error(responseError(response.status));
    if (downloadName(response) !== name) throw new Error('The filename changed. Retry to check the file again.');
    if (handle) {
        await saveDownload(response, () => handle.createWritable(), signal);
        file.state = 'saved';
    } else {
        const blob = await fallbackDownload(response, signal);
        signal.throwIfAborted();
        blobUrl = URL.createObjectURL(blob);
        if (navigator.userActivation?.isActive) handoff(file);
        else file.state = 'handoff';
    }
}

function handoff(file: Transfer) {
    if (!blobUrl || !file.name) return;
    const handedUrl = blobUrl;
    const link = document.createElement('a');
    link.href = handedUrl;
    link.download = file.name;
    link.click();
    blobUrl = undefined;
    setTimeout(() => URL.revokeObjectURL(handedUrl), 1000);
    file.state = 'handed';
    restoreQueueFocus();
}

function cancel() {
    transferRequest?.abort();
    releaseBlob();
    for (const file of queue.value) {
        if (file.state === 'pending' || file === current.value) file.state = 'cancelled';
    }
    restoreQueueFocus();
}

const unsubscribe = onAccessLost(() => { cancel(); detailRequest?.abort(); emit('close'); });
onMounted(() => {
    previousFocus = document.activeElement as HTMLElement | null;
    dialog.value?.showModal();
    if (single) void readDetails(single.id);
});
onBeforeUnmount(() => {
    unsubscribe();
    detailRequest?.abort();
    transferRequest?.abort();
    releaseBlob();
    dialog.value?.close();
    previousFocus?.focus();
});
</script>

<template>
    <dialog ref="dialog" class="download-dialog" aria-labelledby="gallery-download-title" @cancel.prevent="emit('close')">
        <div class="download-heading">
            <h2 id="gallery-download-title">{{ single ? 'Download photograph' : 'Download photographs' }}</h2>
            <button type="button" @click="emit('close')">Close</button>
        </div>
        <p ref="download-target" tabindex="-1">{{ single?.name ?? `${captures.length} photographs selected` }}</p>
        <p v-if="!online" class="notice" role="status">Offline. Reconnect to continue downloads.</p>
        <div v-if="!queue.length" class="download-choices">
            <p v-if="single && reading === single.id" role="status">Checking available files…</p>
            <template v-else-if="single && !details[single.id]">
                <p role="status">The file choices are unavailable.</p>
                <button type="button" :disabled="!online" @click="retryDetails(single.id, $event)">Retry choices</button>
            </template>
            <template v-else>
                <ul v-if="jpegAvailable && !choosingVariants" class="download-list">
                    <li v-for="(option, index) in jpegChoices" :key="option.choice">
                        <button type="button" :disabled="!online" @click="chooseJpeg(index)">{{ option.label }}</button>
                        <span class="muted">{{ option.description }}</span>
                    </li>
                </ul>
                <p v-else-if="single && !jpegAvailable" class="muted">No primary JPEG is available for this photograph.</p>
                <template v-if="mayChooseOriginals">
                    <ul v-if="single" class="download-list">
                        <template v-for="file in originalFiles(single)" :key="file.assetId">
                            <li v-if="file.assetId !== details[single.id]?.previewAssetId">
                                <button type="button" :disabled="!online" @click="begin([file])">{{ file.label }}</button>
                                <span class="muted">Original file · embedded metadata included</span>
                            </li>
                        </template>
                    </ul>
                    <button v-else-if="!choosingVariants" ref="variant-action" type="button" @click="showVariants(true)">Choose original files</button>
                    <template v-else>
                        <p ref="variant-title" class="muted" tabindex="-1">Original files may include camera or location metadata.</p>
                        <div class="download-actions">
                            <button type="button" class="primary" :disabled="!variants.length || !online" @click="begin(variants)">Save {{ variants.length }} original {{ variants.length === 1 ? 'file' : 'files' }}</button>
                            <button type="button" @click="showVariants(false)">Back to JPEG choices</button>
                        </div>
                        <div class="download-variants" role="region" aria-label="Photographs and original files" tabindex="0">
                            <details v-for="photograph in captures" :key="photograph.id" name="gallery-download-originals" class="section-disclosure" @toggle="($event.target as HTMLDetailsElement).open && readDetails(photograph.id)">
                                <summary><UIcon name="i-lucide-chevron-right" class="disclosure-chevron" aria-hidden="true" />{{ photograph.name }}</summary>
                                <p v-if="reading === photograph.id" role="status">Checking original files…</p>
                                <template v-else-if="details[photograph.id]">
                                    <ul class="download-list">
                                        <li v-for="file in originalFiles(photograph)" :key="file.assetId">
                                            <label class="download-variant"><input type="checkbox" :checked="variants.some(item => item.assetId === file.assetId)" @change="selectVariant(file, ($event.target as HTMLInputElement).checked)" />{{ file.label }}</label>
                                        </li>
                                    </ul>
                                    <p v-if="!originalFiles(photograph).length">No original files are available.</p>
                                </template>
                                <template v-else-if="details[photograph.id] === null">
                                    <p>The original file choices are unavailable.</p>
                                    <button type="button" :disabled="!online" @click="retryDetails(photograph.id, $event)">Retry original choices</button>
                                </template>
                            </details>
                        </div>
                    </template>
                </template>
            </template>
        </div>
        <div v-else class="download-queue">
            <h3 ref="queue-title" tabindex="-1">{{ queue.length === 1 ? 'File status' : `${queue.length} files` }}</h3>
            <p v-if="recent" class="download-current" role="status">
                <strong>{{ recent.capture.name }} · {{ recent.label }}</strong>
                <span class="muted">{{ recent.error || statuses[recent.state] }}</span>
            </p>
            <div class="download-actions">
                <button v-if="current?.state === 'ready'" ref="next-action" type="button" class="primary" :disabled="running || !online" @click="save(current)">Save file</button>
                <button v-else-if="current?.state === 'handoff'" ref="next-action" type="button" class="primary" @click="handoff(current)">Send to browser</button>
                <button v-else-if="!current && next" ref="next-action" type="button" class="primary" :disabled="running || !online" @click="prepare(next)">Save next file</button>
                <button v-if="current || next" type="button" @click="cancel">{{ queue.length === 1 ? 'Cancel download' : 'Cancel remaining files' }}</button>
            </div>
            <ol v-if="queue.length > 1 || recent?.state === 'failed' || recent?.state === 'cancelled'" class="download-list download-results" aria-label="Download results" tabindex="0">
                <li v-for="file in queue" :key="`${file.capture.id}:${file.assetId ?? file.choice}`">
                    <strong>{{ file.capture.name }} · {{ file.label }}</strong>
                    <span class="muted">{{ file.error || statuses[file.state] }}</span>
                    <button v-if="file.state === 'failed' || file.state === 'cancelled'" type="button" :aria-label="`Retry ${file.capture.name} · ${file.label}`" :disabled="!!current || running || !online" @click="prepare(file)">Retry</button>
                </li>
            </ol>
        </div>
    </dialog>
</template>

<style scoped>
.download-dialog { width: min(580px, calc(100vw - 32px)); max-height: calc(100dvh - 32px); margin: auto; overflow: auto; padding: clamp(16px, 4vw, 24px); background: var(--surface); color: var(--text); border: 1px solid var(--border); border-radius: 10px; overflow-wrap: anywhere; }
.download-dialog[open], .download-choices, .download-queue { display: flex; flex-direction: column; }
.download-dialog::backdrop { background: #000a; }
.download-heading, .download-actions { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; }
.download-heading { justify-content: space-between; }
.download-choices, .download-queue, .download-results, .download-variants { min-height: 0; }
.download-results, .download-variants { overflow: auto; }
.download-variants { margin-top: 12px; }
.download-current span { display: block; }
.download-dialog h2 { font-size: 1.25rem; }
.download-dialog h3 { margin-top: 16px; }
.download-dialog p { margin-block: 8px; }
.download-list { list-style: none; padding: 0; margin-block: 12px; }
.download-list li { display: flex; align-items: center; flex-wrap: wrap; gap: 4px 12px; padding-block: 8px; border-bottom: 1px solid var(--border); }
.download-list .muted { flex: 1 1 180px; }
.download-results strong { flex: 1 0 100%; }
.download-variant { display: flex; align-items: center; gap: 8px; min-height: 44px; cursor: pointer; }
.download-dialog details + details { margin-top: 8px; }
</style>
