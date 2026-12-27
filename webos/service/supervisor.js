// Runs the engine binary and restarts it when it fails. While it is down, this
// answers on the engine's API port with the reason, because a TV offers no
// other way to see it. The counterpart of service/Supervisor.cs.
'use strict';

var spawn = require('child_process').spawn;
var fs = require('fs');
var http = require('http');

var API_PORT = 18097;
// Many TVs have a 64-bit CPU with a 32-bit system, so try, fastest first.
var ARCHITECTURES = ['arm64', 'armv7', 'x86_64', 'x86'];

// options: {binaries, web, args: [more for the engine], data: [directories to
// try], log, onIdle}
module.exports = function createSupervisor(options) {
    var state = null;    // directory for the engine's state
    var running = false;
    var endReport = null; // ends a running report() early
    var child = null;
    var works = null;    // architecture that is known to run
    var delay = 3;       // seconds until the next round

    function stateDirectory() {
        if (state) return state;
        var errors = [];
        for (var i = 0; i < options.data.length; i++) {
            var dir = options.data[i];
            try {
                try { fs.mkdirSync(dir, 448); } catch (e) { if (e.code !== 'EEXIST') throw e; } // 0700
                fs.writeFileSync(dir + '/.test', '');
                fs.unlinkSync(dir + '/.test');
                state = dir;
                return dir;
            } catch (e) {
                errors.push(e.message);
            }
        }
        throw new Error('no place to store data: ' + errors.join('; '));
    }

    function start() {
        if (running) return;
        stateDirectory();
        running = true;
        round(works ? [works] : ARCHITECTURES.slice(), []);
    }

    function round(architectures, errors) {
        var arch = architectures.shift();
        if (!arch) {
            if (!errors.length) errors.push('the package contains no engine');
            report(errors.join('\n'), delay, function () {
                if (running) round(works ? [works] : ARCHITECTURES.slice(), []);
            });
            delay = Math.min(delay * 2, 30);
            return;
        }
        var exe = options.binaries + '/engine-' + arch;
        if (!fs.existsSync(exe)) {
            round(architectures, errors);
            return;
        }
        var started = Date.now();
        runOnce(exe, function (error) {
            if (error === null) {
                options.log('engine finished');
                running = false;
                options.onIdle();
                return;
            }
            options.log(arch + ': ' + error);
            errors.push(arch + ': ' + error);
            if (Date.now() - started > 20000) {
                works = arch;
                delay = 1;
                architectures = [];
            }
            round(architectures, errors);
        });
    }

    // done(null) when the engine finished on its own accord, else the error.
    function runOnce(exe, done) {
        var last = [];
        var finished = false;
        function finish(error) {
            if (finished) return;
            finished = true;
            child = null;
            done(error);
        }
        function onData(data) {
            last = last.concat(String(data).split('\n').filter(Boolean)).slice(-5);
        }
        // The installer may drop the permission. If it can't be set, the start fails and says so.
        try { fs.chmodSync(exe, 493); } catch (e) { options.log('chmod: ' + e.message); } // 0755
        try {
            // The engine exits when its stdin closes, which also happens when
            // the TV kills this service.
            child = spawn(exe, ['-dir', stateDirectory(), '-web', options.web].concat(options.args || []));
        } catch (e) {
            finish(e.message);
            return;
        }
        child.on('error', function (e) { finish(e.message); });
        child.stdin.on('error', function () {});
        child.stdout.on('data', onData);
        child.stderr.on('data', onData);
        child.on('close', function (code, signal) {
            finish(code === 0 ? null : (signal ? 'signal ' + signal : 'exit code ' + code) + '\n' + last.join('\n'));
        });
    }

    // Answers requests with the error for the given time.
    function report(error, seconds, done) {
        var server = http.createServer(function (request, response) {
            var status = request.url.indexOf('/status') === 0;
            var ok = request.method === 'GET' && (status || request.url.indexOf('/log') === 0);
            response.writeHead(ok ? 200 : 503, {
                'Content-Type': (status ? 'application/json' : 'text/plain') + '; charset=utf-8',
                'Access-Control-Allow-Origin': '*',
                'Cache-Control': 'no-store',
                'Connection': 'close'
            });
            response.end(status ? JSON.stringify({ state: 'EngineFailed', error: error }) : error);
        });
        server.on('error', function (e) { options.log('reporting the error: ' + e.message); });
        server.listen(API_PORT, '127.0.0.1');
        var timer = setTimeout(end, seconds * 1000);
        endReport = end;
        function end() {
            endReport = null;
            clearTimeout(timer);
            try { server.close(); } catch (e) { /* it never listened */ }
            done();
        }
    }

    return {
        start: start,
        // Takes effect at once; the engine reads the file on every request.
        setToken: function (token) {
            fs.writeFileSync(stateDirectory() + '/token', token, { mode: 384 }); // 0600
        },
        stop: function () {
            if (child) {
                child.kill(); // the engine ends cleanly
            } else if (endReport) {
                running = false;
                endReport();
            }
        }
    };
};
