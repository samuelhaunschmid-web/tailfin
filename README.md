<img src="assets/icon.svg" width="64" height="64" alt="">

# TizenTailscale

Tailfin is a Samsung TV app that connects to Jellyfin over Tailscale, without a
travel router or streaming stick. Tailscale and Jellyfin's own web client are in
one package that you sideload.

## Install

You need a phone or computer on the same network as the TV, and a Samsung
account.

1. On the TV, open **Apps**, type `12345` on the remote, switch **Developer
   mode** on, enter the IP address of the phone or computer, and restart the TV.
2. Install [Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung) on the
   phone or computer, pick the TV, choose your own package and select
   `Tailfin-<version>.wgt`. It signs the package for your TV with your Samsung
   account. On an iPhone, Apps2Samsung itself needs a computer once.
3. Open Tailfin, scan the code with your phone and sign in to Tailscale.
4. Pick your Jellyfin server. If it isn't listed, enter its address.

Afterwards the app opens Jellyfin directly. To change the server or sign out of
Tailscale, press OK on **Settings** while the app says "Connecting" or "Opening".

- In the Tailscale admin console, disable key expiry for `samsung-tv`.
  Otherwise the TV asks you to sign in again when its key expires.
- Tailscale access rules must let the TV reach the server's Jellyfin port.
- Installing a newer version over the old one keeps both logins.

## Which TVs

| Tizen | TVs | Status |
|---|---|---|
| 5.5 to 10 | 2020 to 2026 | Every version tested on Samsung's emulators, none on a real TV |
| 5.0 and older | 2019 and before | Not supported: these TVs don't let apps run their own programs |

If a TV refuses to run the engine, the app shows the reason. **Diagnostics**
shows the engine's log.

## How it works

Samsung TVs have no VPN support for apps, so only this app can use the
Tailscale connection; other apps on the TV can't.

- `web/`: the setup page. `tools/package.py` adds Jellyfin's web client.
- `service/`: a small .NET background service, because web apps can't start
  programs. It starts the engine and restarts it when it fails.
- `engine/`: a Go program that runs Tailscale in userspace and forwards
  `127.0.0.1:18096` to the chosen server. The setup page controls it on port
  18097 with a token that only the app knows. It exits after 10 minutes without
  use.

Other apps on the TV could reach the Jellyfin server through port 18096. They
would still need a Jellyfin login.

## Build

Needs Docker, curl and Python 3.

```
./build.sh                    # the package for TVs, in dist/
./build.sh --emulator --test  # also for the TV emulators, and runs the tests
```

The package is unsigned on purpose, as every TV needs its own signature.
Samsung's `tz` tool can't sign this kind of package once it is built;
Apps2Samsung can.

## Bundled software

[jellyfin-web](https://github.com/jellyfin/jellyfin-web) (GPL-2.0), `tizen.js`
from [jellyfin-tizen](https://github.com/jellyfin/jellyfin-tizen) (MPL-2.0) and
[Tailscale](https://github.com/tailscale/tailscale) (BSD-3-Clause). The licence
texts are in the package. This is not an official Jellyfin or Tailscale app.

Created in [T3 Code](https://t3.codes).
