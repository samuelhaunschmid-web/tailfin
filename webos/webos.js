/* 
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 *
 * From https://github.com/jellyfin/jellyfin-webos. Changed for Tailfin: runs
 * in the top window instead of a frame, so it keeps the app's and the TV's
 * details itself.
 */

(function() {
    'use strict';

    var params = {};
    location.search.slice(1).split('&').forEach(function (pair) {
        var i = pair.indexOf('=');
        if (i > 0) params[pair.slice(0, i)] = decodeURIComponent(pair.slice(i + 1));
    });

    // Jellyfin's client would keep trying to sign in to the previous server.
    if (params.server && localStorage.getItem('tailfin_server') !== params.server) {
        localStorage.removeItem('jellyfin_credentials');
        localStorage.setItem('tailfin_server', params.server);
    }

    function getDeviceId() {
        // Use variable '_deviceId2' to mimic jellyfin-web
        var deviceId = localStorage.getItem('_deviceId2');
        if (!deviceId) {
            deviceId = btoa([navigator.userAgent, new Date().getTime()].join('|')).replace(/=/g, '1');
            localStorage.setItem('_deviceId2', deviceId);
        }
        return deviceId;
    }

    var AppInfo = {
        deviceId: getDeviceId(),
        deviceName: 'LG Smart TV',
        appName: 'Jellyfin for WebOS',
        appVersion: '@VERSION@'
    };

    // What the TV can play. Jellyfin waits for it in AppHost.init, but not
    // forever, because it can start without.
    var deviceInfo = null;
    var deviceInfoReady = new Promise(function (resolve) {
        setTimeout(resolve, 3000);
        try {
            webOS.deviceInfo(function (info) {
                deviceInfo = info;
                resolve();
            });
        } catch (e) {
            console.error('deviceInfo', e);
            resolve();
        }
    });

    console.log('WebOS adapter');

    function postMessage(type, data) {
        console.log(type, data);
    }

    // List of supported features
    var SupportedFeatures = [
        'exit',
        'externallinkdisplay',
        'htmlaudioautoplay',
        'htmlvideoautoplay',
        'imageanalysis',
        'physicalvolumecontrol',
        'displaylanguage',
        'otherapppromotions',
        'targetblank',
        'screensaver',
        'subtitleappearancesettings',
        'subtitleburnsettings',
        'chromecast',
        'multiserver'
    ];

    window.NativeShell = {
        AppHost: {
            init: function () {
                postMessage('AppHost.init', AppInfo);
                return deviceInfoReady.then(function () { return AppInfo; });
            },

            appName: function () {
                postMessage('AppHost.appName', AppInfo.appName);
                return AppInfo.appName;
            },

            appVersion: function () {
                postMessage('AppHost.appVersion', AppInfo.appVersion);
                return AppInfo.appVersion;
            },

            deviceId: function () {
                postMessage('AppHost.deviceId', AppInfo.deviceId);
                return AppInfo.deviceId;
            },

            deviceName: function () {
                postMessage('AppHost.deviceName', AppInfo.deviceName);
                return AppInfo.deviceName;
            },

            exit: function () {
                postMessage('AppHost.exit');
                window.close();
            },

            getDefaultLayout: function () {
                postMessage('AppHost.getDefaultLayout', 'tv');
                return 'tv';
            },

            getDeviceProfile: function (profileBuilder) {
                postMessage('AppHost.getDeviceProfile');
                return profileBuilder({
                    enableMkvProgressive: false,
                    enableSsaRender: true,
                    supportsDolbyAtmos: deviceInfo ? deviceInfo.dolbyAtmos : null,
                    supportsDolbyVision: deviceInfo ? deviceInfo.dolbyVision : null,
                    supportsHdr10: deviceInfo ? deviceInfo.hdr10 : null
                });
            },

            getSyncProfile: function (profileBuilder) {
                postMessage('AppHost.getSyncProfile');
                return profileBuilder({ enableMkvProgressive: false });
            },

            supports: function (command) {
                var isSupported = command && SupportedFeatures.indexOf(command.toLowerCase()) != -1;
                postMessage('AppHost.supports', {
                    command: command,
                    isSupported: isSupported
                });
                return isSupported;
            },

            screen: function () {
                return deviceInfo ? {
                    width: deviceInfo.screenWidth,
                    height: deviceInfo.screenHeight
                } : null;
            }
        },

        downloadFile: function (url) {
            postMessage('downloadFile', { url: url });
        },

        enableFullscreen: function () {
            postMessage('enableFullscreen');
        },

        disableFullscreen: function () {
            postMessage('disableFullscreen');
        },

        getPlugins: function () {
            postMessage('getPlugins');
            return [];
        },

        openUrl: function (url, target) {
            postMessage('openUrl', {
                url: url,
                target: target
            });
        },

        updateMediaSession: function (mediaInfo) {
            postMessage('updateMediaSession', { mediaInfo: mediaInfo });
        },

        hideMediaSession: function () {
            postMessage('hideMediaSession');
        }
    };
})();
