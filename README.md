<img src="assets/icon.svg" width="64" height="64" alt="">

# Tailfin

Watch your Jellyfin on the TV from anywhere over Tailscale, without a travel
router. You only need the phone app: choose your TV's brand, follow a few steps,
and it puts what is needed on the TV.

## Which TVs

| System | Brands, for example | What the phone app does | Tested |
|---|---|---|---|
| Tizen 5.5 to 10 (2020 and later) | Samsung | Signs and installs Tailfin; needs a free Samsung account | Tailfin on Samsung's emulator of every version; no real TV |
| webOS | LG | Installs Tailfin; needs a free LG developer account | Against a stand-in; no real TV |
| Fire OS 7 and later | Fire TV sticks and TVs | Installs the official Tailscale and Jellyfin apps | Against an Android emulator; no real Fire TV |
| Google TV, Android TV | Sony, TCL, Xiaomi, some Philips | Shows the way: both official apps are in the Play Store | |
| tvOS | Apple TV | Shows the way: Tailscale and Swiftfin are in the App Store | |
| VIDAA, Titan OS, Roku, Vega OS, others | Hisense, newer Philips | Explains why not: these TVs can't run Tailscale. A Google TV stick helps | |

## Install

1. Download `Tailfin-<version>.apk` from
   [Releases](https://github.com/samuelhaunschmid-web/tailfin/releases) and install it on an Android phone that is on the same Wi-Fi
   as the TV.
2. Choose the brand and follow the steps.
3. On the TV, scan the code with your phone and sign in to Tailscale.
4. Pick your Jellyfin server. If it isn't listed, enter its address.

Afterwards Tailfin opens Jellyfin directly. To change the server or sign out of
Tailscale, press OK on **Settings** while it says "Connecting" or "Opening".

- In the Tailscale admin console, disable key expiry for the TV.
  Otherwise the TV asks you to sign in again when its key expires.
- Tailscale access rules must let the TV reach the server's Jellyfin port.
- Installing a newer version over the old one keeps both logins.
- LG ends Developer Mode after 1000 hours and then removes the app. Tailfin
  extends it once a day while it is in use, and the phone app can do it too.

If a TV refuses to run the engine, the app shows the reason. **Diagnostics**
shows the engine's log.

## How it works

Samsung and LG TVs have no VPN support for apps, so only Tailfin can use the
Tailscale connection; other apps on the TV can't.

- `web/`: the setup page. `tools/package.py` adds Jellyfin's web client.
- `service/` (Samsung, .NET) and `webos/` (LG, Node.js): a small background
  service, because web apps can't start programs. It starts the engine and
  restarts it when it fails.
- `engine/`: a Go program that runs Tailscale in userspace and forwards
  `127.0.0.1:18096` to the chosen server. The setup page controls it on port
  18097 with a token that only the app knows. It exits after 10 minutes without
  use.
- `phone/`: the phone app, a fork of
  [Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung). It carries the
  packages for Samsung and LG.

Other apps on the TV could reach the Jellyfin server through port 18096. They
would still need a Jellyfin login.

## Build

Needs Docker, curl and Python 3; the phone app also an Android SDK.

```
./build.sh                    # the TV packages, in dist/
./build.sh --emulator --test  # also for the TV emulators, and runs the tests
phone/build.sh                # the phone app with the TV packages, in dist/
phone/test.sh                 # its tests
```

`phone/build.sh` makes a signing key in `~/.config/tailfin` the first time. Keep a
copy: without it, nobody can update the app they installed.

## Licence

Tailfin is free and open source. Anyone may use, change and share it, also
commercially. If you share a changed version, share its source code under the same
licence.

- Tailfin itself: [GPL-3.0-or-later](LICENSE).
- The phone app in `phone/`: GPL-3.0-only, like Apps2Samsung; see
  `phone/LICENSE` and `phone/NOTICE.md`.
- Bundled software keeps its own licence, see below.

## Bundled software

[jellyfin-web](https://github.com/jellyfin/jellyfin-web) (GPL-2.0-or-later), `tizen.js`
from [jellyfin-tizen](https://github.com/jellyfin/jellyfin-tizen) and `webos.js`
from [jellyfin-webos](https://github.com/jellyfin/jellyfin-webos) (both MPL-2.0) and
[Tailscale](https://github.com/tailscale/tailscale) (BSD-3-Clause). The licence
texts are in the package. This is not an official Jellyfin or Tailscale app.

Created in [T3 Code](https://t3.codes).
