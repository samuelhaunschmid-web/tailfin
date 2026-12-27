// The setup page: gets the TV onto the tailnet, lets the user pick a Jellyfin
// server, then hands over to Jellyfin's own web client in www/.
(function () {
    'use strict';

    var engine = window.TailfinEngine;
    var KEY = { LEFT: 37, UP: 38, RIGHT: 39, DOWN: 40, ENTER: 13, ESC: 27, BACK: 10009, BACK_LG: 461, IME_DONE: 65376, IME_CANCEL: 65385 };

    var $ = function (id) { return document.getElementById(id); };
    var status = null;       // latest /status reply
    var misses = 0;          // /status requests that failed since
    var launchError = null;
    var startedAt = Date.now();
    var screen = null;       // name of the screen on display
    var shown = '';          // what it shows, to not rebuild it on every poll
    var onBack = null;       // what Back does there; null leaves the app
    var openTimer = null;
    var visit = 0;           // invalidates answers for a screen that was left

    // ---- screens ----

    // buttons: [{label, detail, action}]
    function show(name, title, text, buttons, back) {
        var content = JSON.stringify([name, title, text, buttons]);
        if (screen === name && shown === content) return;
        shown = content;
        var sameScreen = screen === name;
        var focused = sameScreen ? focusables().indexOf(document.activeElement) : -1;
        if (!sameScreen) {
            visit++;
            clearTimeout(openTimer);
            $('extra').textContent = '';
        }
        screen = name;
        onBack = back || null;
        $('title').textContent = title;
        $('text').textContent = text || '';
        $('buttons').textContent = '';
        (buttons || []).forEach(function (b) {
            var el = document.createElement('button');
            el.textContent = b.label;
            if (b.detail) {
                var small = document.createElement('small');
                small.textContent = b.detail;
                el.appendChild(small);
            }
            el.addEventListener('click', b.action);
            $('buttons').appendChild(el);
        });
        focus(Math.max(focused, 0));
    }

    function focusables() {
        return Array.prototype.slice.call(document.querySelectorAll('input, button'));
    }

    function focus(i) {
        var els = focusables();
        if (els.length) els[Math.min(Math.max(i, 0), els.length - 1)].focus();
    }

    function add(tag, className) {
        var el = document.createElement(tag);
        if (className) el.className = className;
        $('extra').appendChild(el);
        return el;
    }

    // Wraps a callback so that it only runs if its screen is still showing.
    function here(f) {
        var v = visit;
        return function () { if (v === visit) f.apply(null, arguments); };
    }

    // ---- following the engine ----

    function poll() {
        engine.requestJSON('GET', '/status', null, 5000, function (err, s) {
            if (err) {
                // One slow answer must not take the user off their screen.
                if (++misses >= 3) status = null;
                engine.launch(function (e) { launchError = e; });
            } else {
                status = s;
                misses = 0;
                launchError = null;
                startedAt = Date.now();
            }
            update();
            setTimeout(poll, 1000);
        });
    }

    // Moves on when the engine's state calls for another screen. Screens that
    // the user is busy with are left alone while the TV is connected.
    function update() {
        $('footer').textContent = status && status.name ? status.name : '';
        if (screen === 'log') return;
        if (!status) {
            var waited = Date.now() - startedAt;
            if (launchError || waited > 30000) {
                show('failed', 'The Tailscale engine did not start',
                    launchError ? 'The TV said: ' + launchError : 'The TV gave no reason. Retrying…',
                    [{ label: 'Close', action: exit }]);
            } else if (screen !== 'starting') {
                show('starting', 'Starting…');
            }
            return;
        }
        switch (status.state) {
        case 'EngineFailed':
            show('failed', 'The Tailscale engine cannot run on this TV',
                status.error + '\n\nRetrying…', [{ label: 'Close', action: exit }]);
            break;
        case 'NeedsLogin':
            showLogin();
            break;
        case 'NeedsMachineAuth':
            if (screen === 'signing-out' || screen === 'signout-failed') break;
            show('approve', 'Waiting for approval',
                'An admin of your tailnet has to approve this TV in the Tailscale admin console, under Machines.',
                [{ label: 'Sign out', action: signOut }]);
            break;
        case 'Running':
            if (['connected', 'servers', 'address', 'unreachable', 'menu', 'signing-out', 'signout-failed'].indexOf(screen) < 0) connected();
            break;
        default:
            show('connecting', 'Connecting to Tailscale…', status.error, [
                { label: 'Diagnostics', action: showLog }
            ]);
        }
    }

    function showLogin() {
        if (!status.authURL) {
            show('login-wait', 'Connect this TV to Tailscale', 'Getting a login link…',
                [{ label: 'Diagnostics', action: showLog }]);
            return;
        }
        var isNew = screen !== 'login';
        if (isNew) {
            show('login', 'Connect this TV to Tailscale',
                'Scan the code with your phone and sign in, or open the link on any device.',
                [{ label: 'Diagnostics', action: showLog }]);
            add('img');
            add('div', 'link');
        }
        var link = document.querySelector('.link');
        if (link.textContent !== status.authURL) {
            link.textContent = status.authURL;
            document.querySelector('#extra img').src = engine.url('/qr.png') + '&' + Date.now();
        }
    }

    // ---- choosing a server ----

    function connected() {
        if (!status.server) {
            findServers();
            return;
        }
        show('connected', 'Connecting to Jellyfin…', status.server, [{ label: 'Settings', action: showMenu }]);
        engine.requestJSON('GET', '/check', null, 25000, here(function (err, server) {
            if (err) {
                show('unreachable', 'Jellyfin is not reachable', status.server + '\n' + err, [
                    { label: 'Try again', action: retry },
                    { label: 'Settings', action: showMenu }
                ]);
                return;
            }
            $('title').textContent = 'Opening ' + server.name + '…';
            // Long enough to reach the Settings button.
            openTimer = setTimeout(function () { openJellyfin(server); }, 1500);
        }));
    }

    function retry() {
        screen = null;
        update();
    }

    function openJellyfin(server) {
        if (window.PalmServiceBridge) {
            // The engine serves the web client there; see webos.js.
            location.replace('http://127.0.0.1:18096/tailfin/index.html?tailfin=' + engine.token +
                '&server=' + encodeURIComponent(server.id));
            return;
        }
        // Jellyfin's client would keep trying to sign in to the previous server.
        if (localStorage.getItem('tailfin_server') !== server.id) {
            localStorage.removeItem('jellyfin_credentials');
            localStorage.setItem('tailfin_server', server.id);
        }
        location.replace('www/index.html');
    }

    function findServers() {
        var back = status.server ? showMenu : null;
        var other = [
            { label: 'Enter an address', action: enterAddress },
            { label: 'Search again', action: function () { screen = null; findServers(); } }
        ];
        if (!back) other.push({ label: 'Settings', action: showMenu });
        show('servers', 'Choose your Jellyfin server', 'Searching your tailnet…', other, back);
        engine.requestJSON('GET', '/servers', null, 20000, here(function (err, servers) {
            var found = (servers || []).map(function (s) {
                return { label: s.name, detail: s.url, action: function () { choose(s.url); } };
            });
            var untouched = focusables()[0] === document.activeElement;
            show('servers', 'Choose your Jellyfin server',
                err ? 'The search failed: ' + err :
                    found.length ? '' : 'None found on the devices that are online. ' +
                        'If your server uses another port or sits behind a subnet router, enter its address.',
                found.concat(other), back);
            // The results went above the buttons.
            if (untouched) focus(0);
            else focus(focusables().indexOf(document.activeElement) + found.length);
        }));
    }

    function enterAddress() {
        show('address', 'Enter the address of your server',
            'A Tailscale name or IP address, for example “nas” or “100.101.102.103:8096”.',
            [], findServers);
        var input = add('input');
        input.type = 'url';
        input.setAttribute('autocapitalize', 'off');
        show('address', $('title').textContent, $('text').textContent, [
            { label: 'Connect', action: function () { if (input.value.trim()) choose(input.value); } },
            { label: 'Back', action: findServers }
        ], findServers);
    }

    var choices = 0;

    function choose(address) {
        var choice = ++choices;
        shown = ''; // the text below is not show()'s
        $('text').textContent = 'Connecting to ' + address + '…';
        engine.requestJSON('POST', '/server', { address: address }, 25000, here(function (err, server) {
            if (choice !== choices) return; // chose another one since
            if (err) {
                $('text').textContent = address + ': ' + err;
                return;
            }
            openJellyfin(server);
        }));
    }

    // ---- settings ----

    function showMenu() {
        show('menu', 'Settings', status && status.tailnet ? 'Tailnet: ' + status.tailnet : '', [
            { label: 'Open Jellyfin', action: retry },
            { label: 'Choose another server', action: findServers },
            { label: 'Diagnostics', action: showLog },
            { label: 'Sign out of Tailscale', action: signOut }
        ], retry);
    }

    function signOut() {
        show('signing-out', 'Signing out…');
        engine.request('POST', '/logout', null, 15000, here(function (err) {
            if (err) {
                show('signout-failed', 'Signing out failed', err, [{ label: 'Back', action: retry }], retry);
            }
        }));
    }

    function showLog() {
        show('log', 'Diagnostics', '', [{ label: 'Back', action: retry }], retry);
        var pre = add('pre');
        (function refresh() {
            engine.request('GET', '/log', null, 5000, here(function (err, text) {
                pre.textContent = err || text;
                pre.scrollTop = pre.scrollHeight;
                setTimeout(here(refresh), 2000);
            }));
        })();
    }

    function exit() {
        if (window.tizen) tizen.application.getCurrentApplication().exit();
        else window.close();
    }

    document.addEventListener('keydown', function (e) {
        var i = focusables().indexOf(document.activeElement);
        var typing = document.activeElement && document.activeElement.tagName === 'INPUT';
        switch (e.keyCode) {
        case KEY.UP: focus(i - 1); break;
        case KEY.DOWN: focus(i + 1); break;
        case KEY.LEFT: case KEY.RIGHT: if (typing) return; break;
        case KEY.ENTER:
            if (!typing) return; // buttons handle it themselves
            focus(i + 1);
            break;
        case KEY.IME_DONE: case KEY.IME_CANCEL: if (typing) focus(i + 1); break;
        case KEY.ESC: case KEY.BACK: case KEY.BACK_LG:
            if (onBack) onBack(); else exit();
            break;
        default: return;
        }
        e.preventDefault();
    });

    show('starting', 'Starting…');
    poll();
})();
