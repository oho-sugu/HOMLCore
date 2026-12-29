const maxReplyBytes = 16 * 1024;
const encoder = new TextEncoder();

export function createDocumentWorker(workerUrl, timeoutMs) {
    if (!Number.isFinite(timeoutMs) || timeoutMs <= 0 || timeoutMs > 2147483647)
        throw new RangeError('Invalid worker deadline.');

    const worker = new Worker(workerUrl);
    const { port1, port2 } = new MessageChannel();
    let sequence = 0;
    let pending;
    let closed = false;

    function settle(error, batch) {
        const request = pending;
        pending = undefined;
        if (!request)
            return;
        clearTimeout(request.timer);
        if (error)
            request.reject(error);
        else
            request.resolve(batch);
    }

    function close(error = new Error('HOML worker closed.')) {
        if (closed)
            return;
        closed = true;
        settle(error);
        port1.close();
        port2.close();
        worker.terminate();
    }

    port1.onmessage = ({ data }) => {
        if (closed || !pending || data?.id !== pending.id)
            return;

        const batch = pending.initializing ? '' : data.batch;
        if (data.ok !== true || typeof batch !== 'string' || batch.length > maxReplyBytes ||
            encoder.encode(batch).length > maxReplyBytes) {
            close(new Error('HOML worker evaluation failed.'));
            return;
        }
        settle(null, batch);
    };
    port1.onmessageerror = () => close(new Error('HOML worker reply could not be decoded.'));
    worker.onerror = event => {
        event.preventDefault();
        close(new Error('HOML worker failed.'));
    };

    function send(command, initializing = false) {
        if (closed || pending)
            return Promise.reject(new Error('HOML worker unavailable.'));

        const id = ++sequence;
        return new Promise((resolve, reject) => {
            const timer = setTimeout(() => close(new Error('HOML worker deadline exceeded.')), timeoutMs);
            pending = { id, timer, resolve, reject, initializing };
            try {
                if (initializing)
                    worker.postMessage({ ...command, id }, [port2]);
                else
                    port1.postMessage({ ...command, id });
            } catch {
                close(new Error('HOML worker request could not be sent.'));
            }
        });
    }

    let initialized = false;
    return {
        async initialize(bootstrap, scripts) {
            if (initialized)
                throw new Error('HOML worker already initialized.');
            await send({ type: 'initialize', bootstrap, scripts }, true);
            initialized = true;
        },
        evaluate(command) {
            if (!initialized || !['start', 'update', 'complete'].includes(command?.type))
                return Promise.reject(new Error('Invalid HOML worker evaluation.'));
            return send(command);
        },
        close: () => close()
    };
}
