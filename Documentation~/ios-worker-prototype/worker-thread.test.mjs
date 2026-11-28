import assert from 'node:assert/strict';
import test from 'node:test';
import { Worker } from 'node:worker_threads';
import { createDocumentWorker } from './launcher.mjs';

class BrowserWorkerAdapter {
    static instances = [];

    constructor(url) {
        this.thread = new Worker(url);
        this.thread.on('error', () => this.onerror?.({ preventDefault() {} }));
        BrowserWorkerAdapter.instances.push(this);
    }

    postMessage(data, [port]) {
        this.thread.postMessage({ data, port }, [port]);
    }

    terminate() {
        this.exit = this.thread.terminate();
    }
}

globalThis.Worker = BrowserWorkerAdapter;

test('a deadline terminates a real worker thread without stopping its neighbor', async () => {
    const url = new URL('./worker-thread.cjs', import.meta.url);
    const slow = createDocumentWorker(url, 1000);
    const neighbor = createDocumentWorker(url, 5000);
    const bootstrap = `
        let batch = '';
        globalThis.__homlDrain = () => batch;
        globalThis.__homlComplete = () => {};
    `;
    try {
        await Promise.all([
            slow.initialize(bootstrap, [
                'function update() { Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, 10000); }'
            ]),
            neighbor.initialize(bootstrap, [
                "const result = 'ready';",
                'function start() { batch = result; }'
            ])
        ]);
        const overdue = assert.rejects(slow.evaluate({ type: 'update' }), /deadline exceeded/);
        await overdue;
        const [retired, running] = BrowserWorkerAdapter.instances;
        assert.equal(await retired.exit, 1);
        assert.equal(running.exit, undefined);
        assert.equal(await neighbor.evaluate({ type: 'start' }), 'ready');
    } finally {
        slow.close();
        neighbor.close();
        await Promise.all(BrowserWorkerAdapter.instances.map(worker => worker.exit));
    }
});
