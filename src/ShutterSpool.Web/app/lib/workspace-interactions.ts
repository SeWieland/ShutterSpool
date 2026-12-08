import type { CaptureCurationResponse, CaptureDetailResponse, CaptureInboxItemResponse } from '../api/models';

export function previewSourceId(capture?: CaptureInboxItemResponse | CaptureDetailResponse | null) {
    const id = (capture && 'previewAssetId' in capture ? capture.previewAssetId : undefined)
        ?? capture?.assets?.find(asset => asset.isPrimary && asset.variant === 'JPEG')?.id;
    if (!id) return undefined;
    const state = capture?.retention?.availableOriginals?.find(original => original.assetId === id)?.state;
    return state && state !== 'available' ? null : id;
}

const deliveryStates: Record<string, { label: string; icon: string; tone: string }> = {
    Delivered: { label: 'Delivered', icon: 'i-lucide-check-check', tone: 'success' },
    Pending: { label: 'Queued', icon: 'i-lucide-clock', tone: 'pending' },
    Running: { label: 'Delivering', icon: 'i-lucide-loader', tone: 'pending' },
    RetryWait: { label: 'Retry scheduled', icon: 'i-lucide-timer-reset', tone: 'pending' },
    Failed: { label: 'Delivery failed', icon: 'i-lucide-circle-alert', tone: 'attention' },
    Ambiguous: { label: 'Delivery needs checking', icon: 'i-lucide-circle-help', tone: 'attention' },
    Disabled: { label: 'Delivery paused', icon: 'i-lucide-pause', tone: 'attention' },
    Superseded: { label: 'Replaced', icon: 'i-lucide-history', tone: 'muted' },
    Matched: { label: 'Delivery rule matched', icon: 'i-lucide-route', tone: 'pending' },
    NoMatch: { label: 'No matching rule', icon: 'i-lucide-route-off', tone: 'attention' },
    InvalidTarget: { label: 'Invalid destination path', icon: 'i-lucide-folder-x', tone: 'attention' },
    DestinationDisabled: { label: 'Destination disabled', icon: 'i-lucide-pause', tone: 'attention' },
};
export function deliveryPresentation(state?: string | null) {
    return deliveryStates[state ?? ''] ?? { label: 'Status unavailable', icon: 'i-lucide-info', tone: 'muted' };
}

function remainingReleaseTime(seconds: number) {
    const minutes = Math.floor(seconds / 60), hours = Math.floor(minutes / 60);
    if (hours >= 24) return `${Math.floor(hours / 24)}d ${hours % 24}h`;
    if (hours > 0) return `${hours}h ${minutes % 60}m`;
    if (minutes > 0) return `${minutes}m ${seconds % 60}s`;
    return `${seconds}s`;
}

export function curationTiming(curation: CaptureCurationResponse | null | undefined, now: number) {
    if (!curation) return { icon: 'i-lucide-info', title: 'Delivery stage could not be checked', fraction: undefined, urgent: false };
    if (curation?.releasedAt) return { icon: 'i-lucide-check', title: 'Released', fraction: undefined, urgent: false };
    if (curation?.held) return { icon: 'i-lucide-pause', title: 'Held · release paused', fraction: undefined, urgent: false };
    const due = curation?.releaseDueAt?.getTime();
    if (due == null || !Number.isFinite(due)) return { icon: 'i-lucide-clock', title: 'Waiting for release', fraction: undefined, urgent: false };
    const seconds = Math.max(0, Math.ceil((due - now) / 1000));
    const duration = curation?.delaySeconds;
    const fraction = duration != null && duration > 0 ? Math.max(0, Math.min(1, (due - now) / (duration * 1000))) : undefined;
    return { icon: 'i-lucide-clock', title: seconds ? `Waiting · release in ${remainingReleaseTime(seconds)}` : 'Release due · waiting for server', fraction, urgent: fraction != null && fraction <= .2 };
}

export function ratingInterval(anchor: number, value: number) {
    return { rating: Math.min(anchor, value), ratingMaximum: Math.max(anchor, value) };
}
export function zoomAround(current: number, offset: {
    x: number;
    y: number;
}, requested: number, point: {
    x: number;
    y: number;
}) {
    const zoom = Math.min(6, Math.max(1, requested));
    return { zoom, offset: { x: point.x - (point.x - offset.x) * zoom / current, y: point.y - (point.y - offset.y) * zoom / current } };
}
export function clampPan(offset: {
    x: number;
    y: number;
}, zoom: number, photo: {
    width: number;
    height: number;
}, viewport: {
    width: number;
    height: number;
}) {
    const x = Math.max(0, (photo.width * zoom - viewport.width) / 2);
    const y = Math.max(0, (photo.height * zoom - viewport.height) / 2);
    return { x: Math.min(x, Math.max(-x, offset.x)), y: Math.min(y, Math.max(-y, offset.y)) };
}
export function effectiveMotion(preference: string, systemReduced: boolean, visible: boolean, online: boolean) {
    return visible && online && (preference === 'full' || preference === 'system' && !systemReduced);
}
export function formatFileSize(bytes?: number | null, maximumFractionDigits = 1) {
    if (bytes == null) return 'Unavailable';
    const unit = bytes > 0 ? Math.min(4, Math.floor(Math.log(bytes) / Math.log(1024))) : 0;
    return `${(bytes / 1024 ** unit).toLocaleString('en', { maximumFractionDigits })} ${['B', 'KiB', 'MiB', 'GiB', 'TiB'][unit]}`;
}
export function reconcileCaptures<T extends {
    id?: string | null;
    acceptedAt?: Date | string | null;
}>(retained: T[], incoming: T[], append: boolean, afterId = retained.at(-1)?.id ?? '', oldestFirst = false) {
    if (!append && !incoming.length)
        return [];
    const fresh = new Set(incoming.map(row => row.id));
    const timestamp = (row: T) => typeof row.acceptedAt === 'string' ? Date.parse(row.acceptedAt) : row.acceptedAt?.getTime() ?? Number.NaN;
    const boundary = incoming.at(-1);
    const boundaryTime = boundary ? timestamp(boundary) : Number.NaN;
    // Dates lose PostgreSQL sub-millisecond precision; never infer equal-millisecond keyset order from IDs.
    const keep = (row: T) => {
        const time = timestamp(row);
        return !fresh.has(row.id) && (append || !Number.isFinite(time) || !Number.isFinite(boundaryTime) || (oldestFirst ? time >= boundaryTime : time <= boundaryTime));
    };
    const anchor = append ? retained.findIndex(row => row.id === afterId) + 1 : 0;
    const rows = [...retained.slice(0, anchor).filter(keep), ...incoming, ...retained.slice(anchor).filter(keep)];
    return [...new Map(rows.map(row => [row.id, row])).values()];
}
