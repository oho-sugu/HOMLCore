import assert from 'node:assert/strict';
import test from 'node:test';
import { createDocumentWorker } from './launcher.mjs';

class TestWorker {
    static instances = [];

    constructor() {
        TestWorker.instances.push(this);
    }

    postMessage({ id }, [port]) {
        this.port = port;
        port.onmessage = ({ data }) => {
            this.request = data;
            if (data.type === 'start')
                port.postMessage({ id: data.id, ok: true, batch: 'started' });
        };
        port.postMessage({ id, ok: true });
    }

    terminate() {
        this.terminated = true;
        this.port?.close();
    }
}

globalThis.Worker = TestWorker;

test('one evaluation at a time; expiry retires only the affected worker', async () => {
    const first = createDocumentWorker('fixture', 150);
    const second = createDocumentWorker('fixture', 1000);
    try {
        await Promise.all([first.initialize('', []), second.initialize('', [])]);
        const overdue = first.evaluate({ type: 'update' });
        await assert.rejects(first.evaluate({ type: 'start' }), /unavailable/);
        await assert.rejects(overdue, /deadline exceeded/);
        assert.equal(TestWorker.instances[0].terminated, true);
        assert.equal(TestWorker.instances[1].terminated, undefined);
        assert.equal(await second.evaluate({ type: 'start' }), 'started');
        await assert.rejects(first.evaluate({ type: 'start' }), /unavailable/);
    } finally {
        first.close();
        second.close();
    }
});

test('oversized UTF-8 replies are rejected', async () => {
    const launcher = createDocumentWorker('fixture', 1000);
    try {
        await launcher.initialize('', []);
        const worker = TestWorker.instances.at(-1);
        const result = launcher.evaluate({ type: 'update' });
        const rejection = assert.rejects(result, /evaluation failed/);
        worker.port.addEventListener('message', ({ data }) => {
            worker.port.postMessage({ id: data.id, ok: true, batch: 'あ'.repeat(6000) });
        }, { once: true });
        await rejection;
        assert.equal(worker.terminated, true);
    } finally {
        launcher.close();
    }
});
