import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { runInNewContext } from 'node:vm';

const builder = fileURLToPath(new URL('./build-page.mjs', import.meta.url));

test('generated page installs a host interface behind a nonce and a deny-by-default CSP', async () => {
    const page = execFileSync(process.execPath, [builder], { encoding: 'utf8' });
    const policy = /http-equiv="Content-Security-Policy" content="([^"]+)"/.exec(page)[1];
    assert.match(policy, /default-src 'none'/);
    assert.match(policy, /connect-src 'none'/);
    assert.match(policy, /worker-src blob:/);

    const module = /<script type="module" nonce="([^"]+)">([\s\S]*?)<\/script>/.exec(page);
    assert.ok(policy.includes(`'nonce-${module[1]}'`));
    await import('data:text/javascript;base64,' + Buffer.from(module[2]).toString('base64'));
    const host = globalThis.homlWorkerHost;
    assert.ok(Object.isFrozen(host));
    await assert.rejects(host.evaluate('missing', { type: 'start' }), /unavailable/);
    host.close('missing');
    let terminated = false;
    globalThis.Worker = class {
        postMessage(_, [port]) { this.port = port; }
        terminate() {
            this.port.close();
            terminated = true;
        }
    };
    const pending = assert.rejects(host.open('initializing', '', [], 1000), /worker closed/);
    host.shutdown();
    await pending;
    assert.equal(terminated, true);
    host.shutdown();
    await assert.rejects(host.open('late', '', [], 1000), /host closed/);
});

test('exports an executable bootstrap for the native fixture', () => {
    const bootstrap = execFileSync(process.execPath, [builder, '--bootstrap'], { encoding: 'utf8' });
    const batch = runInNewContext(bootstrap + '\nhoml.setPosition("indicator", 0.6, 0, 0); __homlDrain();');
    assert.deepEqual(JSON.parse(batch).requests, [{ id: 'indicator', operation: 'position', x: 0.6, y: 0, z: 0 }]);
});
