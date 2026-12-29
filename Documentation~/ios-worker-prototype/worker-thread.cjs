// Node adapter for exercising the browser worker protocol on a real thread.
const { readFileSync } = require('node:fs');
const { join } = require('node:path');
const { runInThisContext } = require('node:vm');
const { parentPort } = require('node:worker_threads');

const blobs = new Map();
let nextUrl = 0;
globalThis.Blob = class {
    constructor([source]) { this.source = source; }
};
URL.createObjectURL = blob => {
    blobs.set(++nextUrl, blob);
    return nextUrl;
};
URL.revokeObjectURL = url => blobs.delete(url);
globalThis.importScripts = url => runInThisContext(blobs.get(url).source);
globalThis.addEventListener = (type, listener) => {
    parentPort.once(type, ({ data, port }) => listener({ data, ports: [port] }));
};

runInThisContext(readFileSync(join(__dirname, 'worker.js'), 'utf8'));
