import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { createHash, randomUUID } from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { after, before, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const root = fileURLToPath(new URL('../', import.meta.url));
const scratch = fs.mkdtempSync(path.join(os.tmpdir(), 'Chrome Profile Switch '));
const extracted = path.join(scratch, 'ChromeProfileSwitch');
const hostExe = path.join(extracted, 'host', 'ChromeProfileSwitch.exe');
const archive = path.join(root, 'dist', 'ChromeProfileSwitch.zip');
const read = name => fs.readFileSync(path.join(extracted, name), 'utf8');
const json = name => JSON.parse(read(name));
let entries;

function run(command, args, options = {}) {
    const result = spawnSync(command, args, { windowsHide: true, timeout: 20000, ...options });
    assert.ifError(result.error);
    return result;
}

function powershell(script, env = {}) {
    const preamble = "$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); ";
    const result = run('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', preamble + script], {
        env: { ...process.env, ...env }, encoding: 'utf8',
    });
    assert.equal(result.status, 0, result.stderr);
    return result.stdout.trim();
}

before(() => {
    entries = powershell([
        'Add-Type -AssemblyName System.IO.Compression.FileSystem',
        '$zip = [IO.Compression.ZipFile]::OpenRead($env:CPS_ARCHIVE)',
        'try { $zip.Entries.FullName } finally { $zip.Dispose() }',
        '[IO.Compression.ZipFile]::ExtractToDirectory($env:CPS_ARCHIVE, $env:CPS_EXTRACT)',
    ].join('; '), { CPS_ARCHIVE: archive, CPS_EXTRACT: scratch }).split(/\r?\n/);
});

after(() => fs.rmSync(scratch, { recursive: true, force: true }));

test('the ZIP contains the installation files under one portable directory', () => {
    const sourceFiles = [
        'README.md', 'LICENSE', 'install.cmd', 'host/native-messaging.json',
        ...['background.js', 'icon.png', 'manifest.json', 'marker.js', 'options.html',
            'options.js', 'popup.html', 'popup.js', 'switching.html'].map(file => 'extension/' + file),
    ];
    const expected = [...sourceFiles, 'host/ChromeProfileSwitch.exe'].map(file => 'ChromeProfileSwitch/' + file);
    assert.deepEqual(entries.sort(), expected.sort());
    for (const file of sourceFiles) {
        assert.deepEqual(fs.readFileSync(path.join(extracted, file)), fs.readFileSync(path.join(root, file)), file);
    }
    const version = json('extension/manifest.json').version;
    const exeVersion = powershell('[Diagnostics.FileVersionInfo]::GetVersionInfo($env:CPS_EXE).FileVersion', { CPS_EXE: hostExe });
    assert.equal(exeVersion, version + '.0');
});

test('packaged Chrome and native manifests agree with the compiled host', () => {
    const extension = json('extension/manifest.json');
    const digest = createHash('sha256').update(Buffer.from(extension.key, 'base64')).digest('hex');
    const id = Array.from(digest.slice(0, 32), n => 'abcdefghijklmnop'[parseInt(n, 16)]).join('');
    const origin = 'chrome-extension://' + id + '/';
    const native = json('host/native-messaging.json');
    assert.deepEqual(native.allowed_origins, [origin]);
    assert.equal(native.path, path.basename(hostExe));
    assert.deepEqual(extension.permissions.sort(), ['nativeMessaging', 'tabs']);
    assert.equal(extension.commands._execute_action.global, false);
    assert.equal(extension.commands._execute_action.suggested_key.windows, 'Ctrl+Shift+X');

    const payload = Buffer.from(JSON.stringify({ operation: 'identify-source' }));
    const header = Buffer.alloc(4);
    header.writeUInt32LE(payload.length);
    const input = Buffer.concat([header, payload]);
    const accepted = run(hostExe, [origin, '--parent-window=0'], { input });
    assert.equal(accepted.status, 0);
    assert.equal(accepted.stdout.readUInt32LE(0), accepted.stdout.length - 4);
    assert.equal(JSON.parse(accepted.stdout.subarray(4)).ok, false);
    assert.equal(run(hostExe, ['chrome-extension://unrelated/'], { input }).status, 1);
});

test('installation registers this location and uninstall respects ownership', () => {
    const file = path.join(extracted, 'install.cmd');
    const hostName = json('host/native-messaging.json').name;
    const key = 'HKCU\\Software\\Google\\Chrome\\NativeMessagingHosts\\' + hostName;
    // Give the test its own registration even on a developer machine with an active install.
    const testKey = key + '.test_' + randomUUID().replaceAll('-', '');
    assert.ok(read('install.cmd').includes(key + '"'));
    fs.writeFileSync(file, read('install.cmd').replace(key + '"', testKey + '"'), 'ascii');
    const inspect = () => powershell('[Microsoft.Win32.Registry]::GetValue($env:CPS_KEY, "", "")', {
        CPS_KEY: testKey.replace('HKCU', 'HKEY_CURRENT_USER'),
    });
    const setup = (...args) => {
        const result = run('cmd.exe', ['/d', '/c', 'install.cmd', ...args], { cwd: extracted });
        assert.equal(result.status, 0, result.stderr.toString());
    };
    try {
        setup();
        assert.equal(inspect(), path.join(extracted, 'host', 'native-messaging.json'));
        setup('/uninstall');
        assert.equal(inspect(), '');
        const other = path.join(scratch, 'other.json');
        assert.equal(run('reg.exe', ['add', testKey, '/ve', '/t', 'REG_SZ', '/d', other, '/f']).status, 0);
        setup('/uninstall');
        assert.equal(inspect(), other);
    } finally {
        run('reg.exe', ['delete', testKey, '/f']);
    }
});

const page = 'https://example.org/document#part';
for (const scenario of [
    { name: 'regular URL', closed: true },
    { name: 'same-page reload', tab: { pendingUrl: page }, closed: true },
    { name: 'rejected launch', success: false },
    { name: 'source navigated', after: { url: 'https://example.org/other' } },
    { name: 'source moved', after: { windowId: 3 } },
    { name: 'temporary URL', tab: { url: 'blob:https://example.org/object' }, dest: 'chrome://newtab/' },
]) {
    test('switch behavior: ' + scenario.name, async () => {
        const tab = { id: 1, windowId: 2, active: true, url: page, ...scenario.tab };
        let sent = false;
        let closed = false;
        const chrome = {
            runtime: {
                getURL: file => 'chrome-extension://fixture/' + file,
                onMessage: { addListener() {} },
                getManifest: () => json('extension/manifest.json'),
            },
            action: { async setBadgeText() {}, async setTitle() {} },
            tabs: {
                get: async () => ({ ...tab, ...(sent && scenario.after) }),
                remove: async id => { assert.ok(sent); assert.equal(id, tab.id); closed = true; },
            },
        };
        const context = vm.createContext({ chrome });
        vm.runInContext(read('extension/background.js'), context);
        context.nativeRequest = async message => {
            sent = true;
            assert.equal(message.operation, 'open');
            assert.equal(message.url, scenario.dest ?? tab.url);
            return { ok: scenario.success ?? true };
        };
        const result = await context.switchProfile({ tabId: tab.id, windowId: tab.windowId, url: tab.url });
        assert.ok(sent);
        assert.equal(Boolean(result.ok), scenario.success ?? true);
        assert.equal(closed, scenario.closed ?? false);
    });
}
