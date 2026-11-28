import { randomBytes } from 'node:crypto';
import { readFileSync } from 'node:fs';

const launcher = readFileSync(new URL('./launcher.mjs', import.meta.url), 'utf8');
const worker = readFileSync(new URL('./worker.js', import.meta.url), 'utf8');
const nonce = randomBytes(16).toString('base64');
const workerSource = JSON.stringify(worker).replaceAll('<', '\\u003c');

process.stdout.write(`<!doctype html>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'nonce-${nonce}' blob:; worker-src blob:; connect-src 'none'; base-uri 'none'; form-action 'none'">
<title>HOML Worker Prototype</title>
<script type="module" nonce="${nonce}">
${launcher}
const documents = new Map();
const workerUrl = URL.createObjectURL(new Blob([${workerSource}], { type: 'text/javascript' }));

function close(id) {
    const documentWorker = documents.get(id);
    documents.delete(id);
    documentWorker?.close();
}

Object.defineProperty(globalThis, 'homlWorkerHost', {
    value: Object.freeze({
        async open(id, bootstrap, scripts, timeoutMs) {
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
        close
    })
});
</script>
`);
