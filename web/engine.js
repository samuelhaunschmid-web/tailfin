// Starts the background service and talks to the engine it runs. Loaded by the
// setup page and by Jellyfin's page. ES5: 2020 TVs run an old Chromium.
(function () {
    'use strict';

    var API = 'http://127.0.0.1:18097';
    var lastLaunch = 0;
    var bridge;

    // On LG, Jellyfin's page has another origin than the setup page and thus
    // its own storage; the setup page passes the token on in the address.
    var passed = /[?&]tailfin=([0-9a-f]+)/.exec(location.search);
    if (passed) localStorage.setItem('tailfin_token', passed[1]);

    // Proves to the engine that requests come from this app and not from a web
    // page in the TV's browser. The service passes it on to the engine.
    var token = localStorage.getItem('tailfin_token');
    if (!token) {
        token = Array.prototype.map.call(crypto.getRandomValues(new Uint8Array(16)), function (b) {
            return ('0' + b.toString(16)).slice(-2);
        }).join('');
        localStorage.setItem('tailfin_token', token);
    }

    function url(path) {
        return API + path + '?token=' + token;
    }

    // Asks the TV to start the service; only passes the token if it
    // runs already.
    // onError gets the reason when the TV refuses.
    function launch(onError) {
        var webos = window.PalmServiceBridge;
        if (!(window.tizen || webos) || Date.now() - lastLaunch < 5000) return;
        lastLaunch = Date.now();
        function failed(e) {
            console.error('engine launch', e);
            if (onError) onError((e && (e.message || e.name)) || String(e));
        }
        if (webos) {
            bridge = new webos(); // kept, or the answer may get lost
            bridge.onservicecallback = function (text) {
                var answer;
                try { answer = JSON.parse(text); } catch (e) { answer = { errorText: text }; }
                if (!answer.returnValue) failed(answer.errorText);
            };
            bridge.call('luna://org.tailfin.app.service/start', JSON.stringify({ token: token }));
            return;
        }
        try {
            // Not a fixed id: installers may rename the package.
            var pkg = tizen.application.getCurrentApplication().appInfo.packageId;
            tizen.application.launchAppControl(
                new tizen.ApplicationControl('http://tizen.org/appcontrol/operation/service', null, null, null,
                    [new tizen.ApplicationControlData('token', [token])]),
                pkg + '.Engine', null, failed);
        } catch (e) {
            failed(e);
        }
    }

    // done(error, text)
    function request(method, path, body, timeout, done) {
        var xhr = new XMLHttpRequest();
        xhr.open(method, url(path));
        xhr.timeout = timeout;
        xhr.onload = function () {
            if (xhr.status === 200) done(null, xhr.responseText);
            else done(xhr.responseText.trim() || 'HTTP ' + xhr.status);
        };
        xhr.onerror = function () { done('no connection to the engine'); };
        xhr.ontimeout = function () { done('no answer'); };
        // Without a content type of its own this needs no CORS preflight.
        xhr.send(body ? JSON.stringify(body) : null);
    }

    function requestJSON(method, path, body, timeout, done) {
        request(method, path, body, timeout, function (err, text) {
            var value;
            if (!err) {
                try { value = JSON.parse(text); } catch (e) { err = 'unreadable answer'; }
            }
            done(err, value);
        });
    }

    // Keeps the engine alive for as long as the app is on screen. The TV may
    // stop the service while the app is in the background.
    function watch() {
        function check() {
            if (document.hidden) return;
            request('GET', '/status', null, 5000, function (err) { if (err) launch(); });
        }
        setInterval(check, 15000);
        document.addEventListener('visibilitychange', check);
    }

    window.TailfinEngine = { token: token, url: url, launch: launch, request: request, requestJSON: requestJSON, watch: watch };
})();
