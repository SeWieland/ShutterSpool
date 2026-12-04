<script setup lang="ts">
import { derivative } from "../lib/api";
import { onAccessLost } from "../lib/session";
import type { DisplayState } from '../lib/gallery-slideshow';
import { previewUpdateListeners, type PreviewUpdate } from '../lib/reconcile';
const props = defineProps<{
    captureId?: string | null;
    profile: "thumbnail" | "detail";
    name: string;
    sourceId?: string | null;
    bindSource?: boolean;
    maximumDimension?: number;
}>();
const emit = defineEmits<{ display: [state: DisplayState]; withdrawn: [] }>();
const element = ref<HTMLElement>();
const displayedUrl = shallowRef("");
const candidateUrl = shallowRef("");
const displayedDimension = shallowRef<number>();
const arrivalUrl = shallowRef("");
const urls = computed(() => [displayedUrl.value, candidateUrl.value].filter(Boolean));
const state = shallowRef<DisplayState>("pending");
let visible = false;
let etag: string | undefined;
let controller: AbortController | undefined;
let observer: IntersectionObserver | undefined;
const updates = inject(previewUpdateListeners, null);
function discardCandidate() {
    if (candidateUrl.value) URL.revokeObjectURL(candidateUrl.value);
    candidateUrl.value = "";
}
function cancel() {
    controller?.abort();
    controller = undefined;
    discardCandidate();
}
function clear(nextState: DisplayState = "pending") {
    cancel();
    if (displayedUrl.value) URL.revokeObjectURL(displayedUrl.value);
    displayedUrl.value = "";
    displayedDimension.value = undefined;
    arrivalUrl.value = "";
    etag = undefined;
    state.value = nextState;
}
function unavailablePreview(response: Response, recheck?: boolean) {
    const temporary = !recheck && (response.status >= 500 || response.status === 429);
    if (temporary && displayedUrl.value && props.sourceId) return;
    clear("unavailable");
    if (props.bindSource && (recheck || response.status === 404)) emit('withdrawn');
}
function applyPreviewResponse({ response, blob, recheck }: Awaited<ReturnType<typeof derivative>>, signal: AbortSignal, dimension?: number) {
    if (response.status === 304) return;
    const previewState = response.headers.get("X-Preview-State")?.toLowerCase();
    if (response.ok && previewState && previewState !== "ready") {
        const deferred = previewState === "pending" || previewState === "unavailable";
        if (props.bindSource && displayedUrl.value && deferred) return;
        clear(previewState === "pending" ? "pending" : "unavailable");
        return;
    }
    if (response.ok && blob)
        return publishPreview(blob, response.headers.get("ETag") ?? undefined, signal, dimension);
    unavailablePreview(response, recheck);
}
async function publishPreview(blob: Blob, nextTag: string | undefined, signal: AbortSignal, dimension?: number) {
    if (etag && nextTag === etag) return;
    const url = candidateUrl.value = URL.createObjectURL(blob);
    await nextTick();
    signal.throwIfAborted();
    // Reveal the same element the browser decoded while the current frame was visible.
    const candidate = element.value!.querySelector<HTMLImageElement>("img[hidden]")!;
    await candidate.decode();
    signal.throwIfAborted();
    const previousUrl = displayedUrl.value;
    arrivalUrl.value = previousUrl ? "" : url;
    displayedUrl.value = url;
    displayedDimension.value = dimension;
    candidateUrl.value = "";
    etag = nextTag;
    state.value = "ready";
    await nextTick();
    if (previousUrl) URL.revokeObjectURL(previousUrl);
}
async function load(force = false) {
    if (!visible || document.hidden || !props.captureId || controller && !force) return;
    if (props.sourceId === null) {
        state.value = "unavailable";
        return;
    }
    if (props.bindSource && !props.sourceId) return;
    cancel();
    const request = controller = new AbortController();
    const dimension = props.maximumDimension;
    if (!displayedUrl.value) state.value = "pending";
    try {
        const result = await derivative(
            props.captureId,
            props.profile,
            request.signal,
            etag,
            dimension,
            props.bindSource ? props.sourceId : undefined,
        );
        request.signal.throwIfAborted();
        await applyPreviewResponse(result, request.signal, dimension);
    } catch {
        if (request.signal.aborted) return;
        if (displayedUrl.value && props.sourceId) discardCandidate();
        else clear("unavailable");
    } finally {
        if (controller === request) controller = undefined;
    }
}
function visibilityChanged() {
    if (document.hidden) cancel();
    else if (visible) void load();
}
const unsubscribe = onAccessLost(() => clear());
function updatePreview({ ids, discard }: PreviewUpdate) {
    if (!props.captureId || ids && !ids.has(props.captureId)) return;
    if (discard) clear("unavailable");
    else void load(true);
}
onMounted(() => {
    updates?.add(updatePreview);
    observer = new IntersectionObserver((entries) => {
        visible = !!entries[0]?.isIntersecting;
        if (visible) void load();
        else cancel();
    });
    if (element.value) observer.observe(element.value);
    document.addEventListener("visibilitychange", visibilityChanged);
});
watch(state, value => emit('display', value));
watch([
    () => props.captureId, () => props.sourceId, () => props.profile, () => props.maximumDimension,
], ([id, sourceId, profile, dimension], [previousId, previousSource, previousProfile, previousDimension]) => {
    if (id !== previousId || sourceId !== previousSource || profile !== previousProfile) {
        clear();
    } else if (dimension !== previousDimension) {
        etag = undefined;
    }
    void load(true);
});
onUnmounted(() => {
    updates?.delete(updatePreview);
    clear();
    observer?.disconnect();
    document.removeEventListener("visibilitychange", visibilityChanged);
    unsubscribe();
});
</script>

<template>
    <div ref="element" class="preview" :class="profile">
        <img
            v-for="url in urls"
            :key="url"
            :src="url"
            :hidden="url === candidateUrl"
            :data-preview-dimension="bindSource && url === displayedUrl ? displayedDimension : undefined"
            :alt="url === displayedUrl ? name : ''"
            :class="{ 'preview-arrival': url === arrivalUrl }"
        />
        <div v-if="!displayedUrl" class="preview-message">
            <span>{{
                state === "pending" ? "Preview pending" : "Preview unavailable"
            }}</span>
        </div>
    </div>
</template>
