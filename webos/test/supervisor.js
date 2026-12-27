// Tests the LG service's supervisor with a real engine:
//   node webos/test/supervisor.js <engine binary for this computer>
'use strict';
var assert = require('assert');
var fs = require('fs');
var http = require('http');
var os = require('os');
var path = require('path');
var createSupervisor = require('../service/supervisor.js');

var engine = process.argv[2];
var temp = fs.mkdtempSync(path.join(os.tmpdir(), 'tailfin-'));
var idle = 0;

function get(url) {
    return new Promise(function (resolve) {
        http.get('http://127.0.0.1:' + url, { agent: false }, function (r) {
            var text = '';
            r.on('data', function (d) { text += d; }).on('end', function () { resolve({ code: r.statusCode, text: text }); });
        }).on('error', function () { resolve({ code: 0 }); });
    });
}
async function until(what, f) {
    for (var end = Date.now() + 20000; Date.now() < end;) {
        if (await f()) { console.log('ok   ' + what); return; }
        await new Promise(function (r) { setTimeout(r, 100); });
    }
    throw new Error('timed out: ' + what);
}
function supervisor(name, binaries) {
    var bin = path.join(temp, name), web = path.join(bin, 'web');
    fs.mkdirSync(web, { recursive: true });
    fs.writeFileSync(path.join(web, 'x.txt'), 'web file');
    Object.keys(binaries).forEach(function (arch) {
        fs.copyFileSync(binaries[arch], path.join(bin, 'engine-' + arch));
        fs.chmodSync(path.join(bin, 'engine-' + arch), 420); // 0644, as if the installer dropped it
    });
    return createSupervisor({
        binaries: bin, web: web, data: ['/proc/not-writable', path.join(temp, name + '-data')],
        log: function (l) { console.log('     ' + l.split('\n')[0]); }, onIdle: function () { idle++; }
    });
}

(async function () {
    var broken = path.join(temp, 'broken');
    fs.writeFileSync(broken, 'not a program');

    var s = supervisor('none', { arm64: broken });
    s.setToken('t'); s.start();
    await until('a failure is reported', async function () {
        var r = await get('18097/status?token=t');
        return r.code === 200 && JSON.parse(r.text).state === 'EngineFailed' && /arm64/.test(r.text);
    });
    s.stop();
    await until('stopping ends the report', async function () { return (await get('18097/status')).code === 0; });

    s = supervisor('good', { arm64: broken, x86_64: engine });
    s.setToken('secret'); s.start(); s.start();
    await until('the engine runs after a wrong architecture', async function () {
        var r = await get('18097/status?token=secret');
        return r.code === 200 && JSON.parse(r.text).state !== 'EngineFailed';
    });
    assert.strictEqual((await get('18097/status?token=other')).code, 403);
    s.setToken('new');
    assert.strictEqual((await get('18097/status?token=new')).code, 200);
    assert.strictEqual((await get('18096/tailfin/x.txt')).text, 'web file');
    assert.strictEqual(fs.statSync(path.join(temp, 'good-data/token')).mode & 511, 384);
    console.log('ok   token and web files');

    s.stop(); // SIGTERM is a clean end
    await until('a clean end is reported', async function () { return idle === 1; });
    s.start();
    await until('it starts again', async function () { return (await get('18097/status?token=new')).code === 200; });
    s.stop();
    await until('and ends', async function () { return idle === 2; });
    fs.rmSync(temp, { recursive: true });
    process.exit(0);
})().catch(function (e) { console.error(e); process.exit(1); });
