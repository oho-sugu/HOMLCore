// Dedicated classic worker for the iOS isolation prototype.
(() => {
    const importClassic = importScripts.bind(globalThis);
    const createUrl = URL.createObjectURL.bind(URL);
    const revokeUrl = URL.revokeObjectURL.bind(URL);
    const ScriptBlob = Blob;

    function loadClassic(source) {
        const url = createUrl(new ScriptBlob([source], { type: 'text/javascript' }));
        try {
            importClassic(url);
        } finally {
            revokeUrl(url);
        }
    }

    addEventListener('message', ({ data, ports }) => {
        const port = ports[0];
        if (data?.type !== 'initialize' || !port)
            return;

        const send = port.postMessage.bind(port);
        const close = port.close.bind(port);
        const messageData = Function.call.bind(
            Object.getOwnPropertyDescriptor(MessageEvent.prototype, 'data').get);
        try {
            loadClassic(data.bootstrap);
            const drain = globalThis.__homlDrain;
            const complete = globalThis.__homlComplete;
            port.onmessage = event => {
                const command = messageData(event);
                const { id, type } = command;
                try {
                    switch (type) {
                        case 'start':
                            if (typeof start === 'function') start();
                            break;
                        case 'update':
                            if (typeof command.click === 'string' && command.click.length > 0 && typeof onClick === 'function')
                                onClick(command.click);
                            if (typeof update === 'function') update();
                            break;
                        case 'complete':
                            complete(command.reply);
                            send({ id, ok: true, batch: '' });
                            return;
                        default:
                            send({ id, ok: false });
                            return;
                    }
                    send({ id, ok: true, batch: drain() });
                } catch {
                    send({ id, ok: false });
                }
            };
            for (const source of data.scripts)
                loadClassic(source);
            send({ id: data.id, ok: true });
        } catch {
            send({ id: data.id, ok: false });
            close();
        }
    }, { once: true });
})();
