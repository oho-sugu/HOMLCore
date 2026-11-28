import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import test from 'node:test';
import { fileURLToPath } from 'node:url';

test('generated page installs a host interface behind a nonce and a deny-by-default CSP', async () => {
    const builder = fileURLToPath(new URL('./build-page.mjs', import.meta.url));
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
});
