export const DownloadChoice = {
    Asset: 'asset',
    OriginalJpeg: 'original-jpeg',
    DefaultJpeg: 'default-jpeg',
    HqJpeg: 'hq-jpeg',
} as const;

export type DownloadChoice = (typeof DownloadChoice)[keyof typeof DownloadChoice];

export const fallbackSizeMessage = 'This browser can download files with a known size up to 64 MiB. Use desktop Chrome over HTTPS for larger files.';
const fallbackSizeLimit = 64 * 1024 * 1024;

export function downloadLength(response: Response) {
    const header = response.headers.get('Content-Length');
    const length = header && /^[0-9]+$/.test(header) ? Number(header) : NaN;
    return Number.isSafeInteger(length) ? length : undefined;
}

export function checkFallbackLength(response: Response) {
    const length = downloadLength(response);
    if (length === undefined || length > fallbackSizeLimit) throw new Error(fallbackSizeMessage);
    return length;
}

export function downloadName(response: Response) {
    const disposition = response.headers.get('Content-Disposition') ?? '';
    const encoded = /;\s*filename\*=UTF-8'[^']*'([^;\s]+)/i.exec(disposition)?.[1];
    const plain = /;\s*filename="((?:[^"\\]|\\.)*)"/i.exec(disposition)?.[1] ??
        /;\s*filename=([^;\s]+)/i.exec(disposition)?.[1];
    let name: string | undefined;
    if (encoded) {
        try { name = decodeURIComponent(encoded); } catch { /* Use the plain fallback. */ }
    }
    return [name, plain].find(value => value && value !== '.' && value !== '..' &&
        !/[\/\\:*?"<>|\u0000-\u001f\u007f]/.test(value));
}

function exactBody(response: Response, length: number, signal: AbortSignal) {
    if (!response.body) throw new Error('The file response was empty. Retry the download.');
    let received = 0;
    return response.body.pipeThrough(new TransformStream<Uint8Array, Uint8Array>({
        transform(chunk, controller) {
            received += chunk.byteLength;
            if (received > length) throw new Error('The file exceeded its reported length. Retry the download.');
            controller.enqueue(chunk);
        },
        flush() {
            if (received !== length) throw new Error('The file was incomplete. Retry the download.');
        },
    }), { signal });
}

export async function saveDownload(response: Response, createWritable: () => Promise<WritableStream<Uint8Array>>, signal: AbortSignal) {
    const length = downloadLength(response);
    if (length === undefined) throw new Error('The file length was unavailable. Retry the download.');
    if (!response.body) throw new Error('The file response was empty. Retry the download.');
    signal.throwIfAborted();
    const writable = await createWritable();
    await exactBody(response, length, signal).pipeTo(writable, { signal });
}

export async function fallbackDownload(response: Response, signal: AbortSignal) {
    const length = checkFallbackLength(response);
    signal.throwIfAborted();
    return new Response(exactBody(response, length, signal), {
        headers: { 'Content-Type': response.headers.get('Content-Type') ?? 'application/octet-stream' },
    }).blob();
}
