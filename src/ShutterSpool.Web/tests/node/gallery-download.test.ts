import assert from 'node:assert/strict';
import { test } from 'vitest';
import { downloadName, fallbackDownload, saveDownload } from '../../app/lib/gallery-download';

const signal = new AbortController().signal;

function response(chunks: number[][], length?: number, headers: HeadersInit = {}) {
    const body = new ReadableStream<Uint8Array>({
        start(controller) {
            for (const chunk of chunks) controller.enqueue(new Uint8Array(chunk));
            controller.close();
        },
    });
    const responseHeaders = new Headers(headers);
    if (length !== undefined) responseHeaders.set('Content-Length', String(length));
    return new Response(body, { headers: responseHeaders });
}

function destination() {
    let contents = [42];
    let aborted = false;
    const staged: number[] = [];
    const writable = new WritableStream<Uint8Array>({
        write(chunk) { staged.push(...chunk); },
        close() { contents = staged; },
        abort() { aborted = true; },
    });
    return { writable, contents: () => contents, aborted: () => aborted };
}

test('decodes the attachment name and rejects path separators', () => {
    assert.equal(downloadName(response([], 0, { 'Content-Disposition': 'attachment; filename="photo.jpg"; filename*=UTF-8\'\'Gr%C3%BCn.jpg' })), 'Grün.jpg');
    assert.equal(downloadName(response([], 0, { 'Content-Disposition': 'attachment; filename="photo.jpg"; filename*=UTF-8\'\'..%2Fprivate.jpg' })), 'photo.jpg');
});

test('writes the entire response before committing the destination', async () => {
    const file = destination();
    await saveDownload(response([[1, 2], [3]], 3), () => Promise.resolve(file.writable), signal);
    assert.deepEqual(file.contents(), [1, 2, 3]);
});

test('an incomplete or oversized body aborts the write and preserves an existing destination', async () => {
    for (const chunks of [[[1]], [[1, 2], [3]]]) {
        const file = destination();
        await assert.rejects(saveDownload(response(chunks, 2), () => Promise.resolve(file.writable), signal), /incomplete|length/i);
        assert.deepEqual(file.contents(), [42]);
        assert.equal(file.aborted(), true);
    }
});

test('cancellation during the body aborts the destination and upstream stream', async () => {
    const abort = new AbortController();
    const file = destination();
    let upstreamCancelled = false;
    let hasStagedBytes!: () => void;
    const started = new Promise<void>(resolve => { hasStagedBytes = resolve; });
    const upstream = new ReadableStream<Uint8Array>({
        start(controller) { controller.enqueue(new Uint8Array([9])); },
        cancel() { upstreamCancelled = true; },
    });
    const writer = file.writable.getWriter();
    const writable = new WritableStream<Uint8Array>({
        async write(chunk) { await writer.write(chunk); hasStagedBytes(); },
        close() { return writer.close(); },
        abort(reason) { return writer.abort(reason); },
    });
    const transfer = saveDownload(new Response(upstream, { headers: { 'Content-Length': '2' } }), () => Promise.resolve(writable), abort.signal);
    await started;
    abort.abort();
    await assert.rejects(transfer, { name: 'AbortError' });
    assert.equal(upstreamCancelled, true);
    assert.equal(file.aborted(), true);
    assert.deepEqual(file.contents(), [42]);
});

test('browser handoff bounds advertised and actual bytes before making a complete blob', async () => {
    await assert.rejects(fallbackDownload(response([[1]]), signal), /64 MiB/);
    await assert.rejects(fallbackDownload(response([], 64 * 1024 * 1024 + 1), signal), /64 MiB/);
    await assert.rejects(fallbackDownload(response([[1, 2]], 1), signal), /length/i);
    const blob = await fallbackDownload(response([[1, 2]], 2), signal);
    assert.deepEqual([...new Uint8Array(await blob.arrayBuffer())], [1, 2]);
});
