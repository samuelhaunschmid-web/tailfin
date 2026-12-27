// The background half of the LG package. LG's web apps can't start processes
// but their Node.js service can, so the app calls this service and it runs the
// engine. ES5: older TVs have a very old Node.js.
'use strict';

var Service = require('webos-service');
var createSupervisor = require('./supervisor.js');

var service = new Service('org.tailfin.app.service');
var keepAlive = null;

var supervisor = createSupervisor({
    binaries: __dirname + '/bin',
    web: __dirname + '/web',
    // The phone app writes this file; see LgTv.cs.
    args: ['-devmode', '/media/developer/temp/tailfin-devmode'],
    // The first one keeps the login when the app is updated.
    data: ['/media/developer/temp/tailfin', __dirname + '/data', '/tmp/tailfin'],
    log: function (line) { console.log(line); },
    onIdle: function () {
        // Without an activity the TV ends the service.
        if (keepAlive) service.activityManager.complete(keepAlive);
        keepAlive = null;
    }
});

// The app passes the token it will use for the engine's API; see requireToken
// in engine/app.go.
service.register('start', function (message) {
    try {
        if (!keepAlive) {
            service.activityManager.create('tailfin', function (activity) { keepAlive = activity; });
        }
        if (message.payload && message.payload.token) supervisor.setToken(message.payload.token);
        supervisor.start();
        message.respond({ returnValue: true });
    } catch (e) {
        message.respond({ returnValue: false, errorCode: 1, errorText: String(e && e.message || e) });
    }
});
