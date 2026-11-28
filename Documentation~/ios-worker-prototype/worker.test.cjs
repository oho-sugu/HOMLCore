const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const worker = fs.readFileSync(path.join(__dirname, 'worker.js'), 'utf8');
const bridge = fs.readFileSync(path.join(__dirname,
    '../../Scripts/Orthoverse/DOM/HomlJavaScriptMessages.cs'), 'utf8');
const bootstrap = /Bootstrap = @"([\s\S]*?)";/.exec(bridge)[1].replaceAll('""', '"');
const replies = [];
const blobs = new Map();
let initialize;
let counter = 0;

class MessageEvent {
    #value;
    constructor(value) { this.#value = value; }
    get data() { return this.#value; }
}

const context = vm.createContext({
    MessageEvent,
    Blob: class {
        constructor([source]) { this.source = source; }
    },
    URL: {
        createObjectURL(blob) { blobs.set(++counter, blob); return counter; },
        revokeObjectURL(url) { blobs.delete(url); }
    },
    importScripts(url) { vm.runInContext(blobs.get(url).source, context); },
    addEventListener(type, listener, options) {
        assert.equal(type, 'message');
        assert.equal(options.once, true);
        initialize = listener;
    }
});
vm.runInContext(worker, context);

const port = { postMessage: value => replies.push(value), close() {} };
initialize({
    ports: [port],
    data: {
        id: 1, type: 'initialize', bootstrap,
        scripts: [
            'const offset = 7;',
            'function start() { homl.setPosition("a", offset, 0, 0); }',
            'function onClick(id) { homl.setVisible(id, false); }'
        ]
    }
});
assert.equal(blobs.size, 0);
assert.equal(replies[0].ok, true);
port.onmessage(new MessageEvent({ id: 2, type: 'start' }));
assert.equal(JSON.parse(replies[1].batch).requests[0].x, 7);
port.onmessage(new MessageEvent({ id: 3, type: 'update', click: 'a' }));
assert.equal(JSON.parse(replies[2].batch).requests[0].operation, 'hide');
port.onmessage(new MessageEvent({ id: 4, type: 'update' }));
assert.equal(replies[3].batch, '');
