import { randomBytes } from 'node:crypto';
import { readFileSync, writeFileSync } from 'node:fs';
import { parseArgs } from 'node:util';

const { values } = parseArgs({ options: { bootstrap: { type: 'boolean' }, output: { type: 'string' } } });

function writeResource(source) {
    writeFileSync(values.output ?? 1, source, 'utf8');
}

if (values.bootstrap) {
    const bridge = readFileSync(new URL('../../Scripts/Orthoverse/DOM/HomlJavaScriptMessages.cs',
        import.meta.url), 'utf8');
    const match = /Bootstrap = @"([\s\S]*?)";/.exec(bridge);
    if (!match)
        throw new Error('HOML JavaScript bootstrap was not found.');
    writeResource(match[1].replaceAll('""', '"'));
    process.exit(0);
}

const launcher = readFileSync(new URL('./launcher.mjs', import.meta.url), 'utf8');
const worker = readFileSync(new URL('./worker.js', import.meta.url), 'utf8');
const nonce = randomBytes(16).toString('base64');
const workerSource = JSON.stringify(worker).replaceAll('<', '\\u003c');

writeResource(`<!doctype html>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'nonce-${nonce}' blob:; worker-src blob:; connect-src 'none'; base-uri 'none'; form-action 'none'">
<title>HOML Worker Prototype</title>
<script type="module" nonce="${nonce}">
${launcher}
const documents = new Map();
let closed = false;
const workerUrl = URL.createObjectURL(new Blob([${workerSource}], { type: 'text/javascript' }));

function close(id) {
    const documentWorker = documents.get(id);
    documents.delete(id);
    documentWorker?.close();
}

Object.defineProperty(globalThis, 'homlWorkerHost', {
    value: Object.freeze({
        async open(id, bootstrap, scripts, timeoutMs) {
            if (closed)
                throw new Error('HOML worker host closed.');
            if (documents.has(id))
                throw new Error('HOML worker already open.');

            const documentWorker = createDocumentWorker(workerUrl, timeoutMs);
            documents.set(id, documentWorker);
            try {
                await documentWorker.initialize(bootstrap, scripts);
            } catch (error) {
                if (documents.get(id) === documentWorker)
                    close(id);
                throw error;
            }
            return true;
        },
        async evaluate(id, command) {
            const documentWorker = documents.get(id);
            if (!documentWorker)
                throw new Error('HOML worker unavailable.');
            return documentWorker.evaluate(command);
        },
        close,
        shutdown() {
            if (closed)
                return;
            closed = true;
            for (const id of documents.keys())
                close(id);
            URL.revokeObjectURL(workerUrl);
        }
    })
});
</script>
`);
