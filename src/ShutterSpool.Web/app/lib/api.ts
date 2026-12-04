import { DefaultRequestAdapter } from "@microsoft/kiota-bundle";
import { HttpClient } from "@microsoft/kiota-http-fetchlibrary";
import { createShutterSpoolClient } from "../api/shutterSpoolClient";
import { accessGeneration, clearAccess, token, onAccessLost } from "./session";
import { withPreviewSlot } from "./preview-queue";
import type { SourceActivity } from './source-activity';
import { getPageWorkspaceId, workspaceRequestHeaders } from './workspace-context';
import { authorizationFailure } from './workspace-permissions';
import { closeWorkspaceAccess, refreshWorkspaceAccess } from './workspace-access';
import type { DownloadChoice } from './gallery-download';

const requests = new Set<AbortController>();
onAccessLost(() => {
    for (const request of requests) request.abort();
    requests.clear();
});

// Commands must never be silently replayed by transport retry middleware.
const http = new HttpClient(undefined, {
    next: undefined,
    execute: async (url, init, options) => {
        const controller = new AbortController();
        const signal = (options?.['shutterspool.abort'] as ReturnType<typeof cancellable> | undefined)?.signal;
        requests.add(controller);
        try {
            const response = await fetch(url, {
                ...init,
                headers: workspaceRequestHeaders(url, init.headers, getPageWorkspaceId()),
                signal: AbortSignal.any([controller.signal, ...(init.signal ? [init.signal] : []), ...(signal ? [signal] : [])]),
            });
            if (response.status === 401 || response.status === 403 || response.status === 503) {
                const problem = await response.clone().json().catch(() => ({}));
                handleFailure({ status: response.status, errorCode: problem.errorCode });
            }
            return response;
        } finally {
            requests.delete(controller);
        }
    },
});
const adapter = new DefaultRequestAdapter(
    {
        authenticateRequest: async (request) => {
            request.headers.add("Authorization", `Bearer ${await token()}`);
        },
    },
    undefined,
    undefined,
    http,
);
adapter.baseUrl = location.origin;
export const api = createShutterSpoolClient(adapter);
export function cancellable(signal: AbortSignal) {
    return { getKey: () => 'shutterspool.abort', signal };
}

export interface SourceAuthenticationObservation {
    sourceId: string;
    outcome: "Succeeded" | "Rejected";
    observedAt: string;
    version: number;
}

export async function readSourceAuthenticationObservations(sourceIds: string[], signal: AbortSignal) {
    if (!sourceIds.length || sourceIds.length > 100)
        throw new RangeError("Source authentication reads are limited to 100 identities.");
    signal.throwIfAborted();
    const result = await api.management.sources.authenticationObservations.get({ queryParameters: { sourceIds }, options: [cancellable(signal)] });
    signal.throwIfAborted();
    if (!result) throw new Error('Source authentication history is unavailable.');
    const items: SourceAuthenticationObservation[] = (result.items ?? []).map(item => {
        if (!item.sourceId || !item.observedAt || !Number.isFinite(item.observedAt.getTime()) ||
            !Number.isSafeInteger(item.version) || (item.outcome !== 'Succeeded' && item.outcome !== 'Rejected'))
            throw new Error('Source authentication history is unavailable.');
        return { sourceId: String(item.sourceId), observedAt: item.observedAt.toISOString(), version: item.version!, outcome: item.outcome };
    });
    return { coverageComplete: result.coverageComplete === true, items };
}

export async function readSourceActivity(sourceIds: string[], signal: AbortSignal, transferIds?: string[]) {
    if (!sourceIds.length || sourceIds.length > 100) throw new RangeError('Activity reads are limited to 100 Sources.');
    if (transferIds && (!transferIds.length || transferIds.length > 100)) throw new RangeError('Activity reads are limited to 100 transfers.');
    signal.throwIfAborted();
    const result = await api.management.activity.transfers.get({ queryParameters: { sourceIds: transferIds ? undefined : sourceIds, transferIds, limit: 100 }, options: [cancellable(signal)] });
    signal.throwIfAborted();
    if (!result?.epoch) throw new Error('Source activity is unavailable.');
    const items: SourceActivity[] = (result.items ?? []).map(item => {
        if (!item.transferId || !item.sourceId || !item.observedAt || !Number.isFinite(item.observedAt.getTime()) ||
            !Number.isSafeInteger(item.version) || !['Receiving', 'AcceptedAwaitingGrouping', 'PreparingPreview', 'Ready', 'FailedUnavailable', 'Stale'].includes(item.phase ?? ''))
            throw new Error('Source activity is unavailable.');
        return { transferId: String(item.transferId), sourceId: String(item.sourceId),
            assetId: item.assetId ? String(item.assetId) : undefined, captureId: item.captureId ? String(item.captureId) : undefined,
            phase: item.phase as SourceActivity['phase'], observedAt: item.observedAt.toISOString(), version: item.version!,
            accepted: item.accepted === true, previewReady: item.previewReady === true };
    });
    return { epoch: result.epoch, coverageComplete: result.coverageComplete === true && !result.nextCursor, items };
}

export function handleFailure(error: unknown) {
    const status =
        (error as { status?: number; responseStatusCode?: number })?.status ??
        (error as { responseStatusCode?: number })?.responseStatusCode;
    const code = (error as { errorCode?: string })?.errorCode;
    const failure = authorizationFailure(status, code);
    if (failure === 'session') clearAccess();
    else if (failure === 'workspace') closeWorkspaceAccess(code === 'membership-revoked');
    return status;
}

export async function requestGalleryDownload(captureId: string, choice: DownloadChoice, assetId: string | undefined,
    method: 'HEAD' | 'GET', signal: AbortSignal) {
    const builder = api.media.captures.byCaptureId(captureId).downloads.byChoice(choice);
    // Both methods share the URL. The pinned Kiota runtime only exposes the GET request builder.
    const request = builder.toGetRequestInformation({ queryParameters: { assetId } });
    const url = new URL(request.URL, adapter.baseUrl).href;
    const headers = workspaceRequestHeaders(url, undefined, getPageWorkspaceId());
    signal.throwIfAborted();
    headers.set('Authorization', `Bearer ${await token()}`);
    signal.throwIfAborted();
    // Kiota's binary response handler buffers the full body. Gallery owns the response stream.
    const response = await fetch(url, { method, headers, signal, cache: 'no-store', redirect: 'error' });
    if (response.status === 401) handleFailure({ status: response.status });
    if (response.status === 403 || response.status === 503) {
        if (method === 'HEAD') {
            void refreshWorkspaceAccess();
        } else {
            const problem = await response.clone().json().catch(() => ({}));
            handleFailure({ status: response.status, errorCode: problem.errorCode });
        }
    }
    return response;
}

interface DerivativeResponse {
    response: Response;
    blob: Blob | undefined;
    recheck?: boolean;
}

async function unavailableDerivative(response: Response, signal: AbortSignal, errorBodyDeadline: AbortController, sourceBound: boolean): Promise<DerivativeResponse> {
    const generation = accessGeneration();
    const timeout = setTimeout(() => errorBodyDeadline.abort(), 10_000);
    try {
        const problem = await response.json().catch(() => null);
        signal.throwIfAborted();
        const code = problem?.errorCode;
        if (sourceBound && code === 'preview-access-unverified')
            return { response, blob: undefined, recheck: true };
        if (generation === accessGeneration() && code !== 'DEPENDENCY_UNAVAILABLE')
            closeWorkspaceAccess();
        return { response, blob: undefined };
    } finally { clearTimeout(timeout); }
}

export async function derivative(
    captureId: string,
    profile: "thumbnail" | "detail",
    signal: AbortSignal,
    etag?: string,
    maximumDimension?: number,
    sourceAssetId?: string,
): Promise<DerivativeResponse> {
    return withPreviewSlot(signal, async () => {
        signal.throwIfAborted();
        const path = `/media/previews/${encodeURIComponent(captureId)}/${profile === "thumbnail" ? "grid" : "detail"}`;
        const query = new URLSearchParams();
        if (maximumDimension) query.set('maximumDimension', String(maximumDimension));
        if (sourceAssetId) query.set('sourceAssetId', sourceAssetId);
        const headers = workspaceRequestHeaders(
            path,
            undefined,
            getPageWorkspaceId(),
        );
        headers.set('Authorization', `Bearer ${await token()}`);
        if (etag) headers.set("If-None-Match", etag);
        const errorBodyDeadline = new AbortController();
        const response = await fetch(
            query.size ? `${path}?${query}` : path,
            { headers, signal: AbortSignal.any([signal, errorBodyDeadline.signal]) },
        );
        signal.throwIfAborted();
        if (response.status === 401 || response.status === 403) {
            // A forbidden preview denies workspace membership; an inaccessible capture returns 404.
            if (response.status === 401) clearAccess();
            else closeWorkspaceAccess(true);
            void response.body?.cancel().catch(() => {});
            return { response, blob: undefined };
        }
        if (response.status === 503)
            return unavailableDerivative(response, signal, errorBodyDeadline, !!sourceAssetId);
        const blob = response.ok ? await response.blob() : undefined;
        return { response, blob };
    });
}

export async function focusCrop(captureId: string, sourceAssetId: string, point: { x: number; y: number }, signal: AbortSignal) {
    const generation = accessGeneration();
    return withPreviewSlot(signal, async () => {
        const request = api.media.previews.byId(captureId).focus.toGetRequestInformation({
            queryParameters: { sourceAssetId, ...point },
        });
        const url = new URL(request.URL, adapter.baseUrl).href;
        const headers = workspaceRequestHeaders(url, undefined, getPageWorkspaceId());
        headers.set('Authorization', `Bearer ${await token()}`);
        signal.throwIfAborted();
        if (generation !== accessGeneration()) throw new DOMException('Access changed', 'AbortError');
        const response = await fetch(url, {
            headers, cache: 'no-store', redirect: 'error',
            signal: AbortSignal.any([signal, AbortSignal.timeout(15_000)]),
        });
        signal.throwIfAborted();
        if (generation !== accessGeneration()) throw new DOMException('Access changed', 'AbortError');
        if (response.status === 401 || response.headers.get('X-ShutterSpool-Access-Denial') === 'membership-revoked') {
            handleFailure({ status: response.status, errorCode: response.headers.get('X-ShutterSpool-Access-Denial') });
        } else if (response.status === 503) {
            const problem = await response.json().catch(() => null);
            signal.throwIfAborted();
            if (generation === accessGeneration() && problem?.errorCode === 'authorization-unavailable')
                handleFailure({ status: response.status, errorCode: problem.errorCode });
            return { response, blob: undefined, recheck: problem?.errorCode !== 'DEPENDENCY_UNAVAILABLE' };
        }
        if (response.ok && response.body && response.headers.get('Content-Type')?.split(';')[0] === 'image/png') {
            let received = 0;
            const body = response.body.pipeThrough(new TransformStream<Uint8Array, Uint8Array>({
                transform(chunk, controller) {
                    received += chunk.byteLength;
                    if (received > 5 * 1024 * 1024) throw new Error('Focus crop exceeded its size limit.');
                    controller.enqueue(chunk);
                },
            }));
            return { response, blob: await new Response(body, { headers: { 'Content-Type': 'image/png' } }).blob() };
        }
        void response.body?.cancel().catch(() => {});
        return { response, blob: undefined };
    });
}
