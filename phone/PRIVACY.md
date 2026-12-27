# Privacy

Tailfin's phone app has no accounts, no telemetry, no analytics and no crash reports. There is no server that
receives anything about you, and the app contacts nothing on the internet until you start something.

| When | Where | What is sent |
| --- | --- | --- |
| You open a brand's page | Every address on your own Wi-Fi | A connection attempt, to find TVs |
| You install on a Samsung TV | `account.samsung.com`, `svdca.samsungqbe.com` (Samsung) | You sign in on Samsung's own page. Samsung gets a certificate request with your account's email address and the TV's device id |
| An expired Samsung certificate authority is renewed, after the app asked | `download.tizen.org` | A download |
| You install on a Fire TV | `pkgs.tailscale.com`, `api.github.com`, `github.com` | Two downloads |
| Developer Mode of an LG TV is extended | `developer.lge.com` (LG) | The session token that LG gave the TV |
| You tap a link | Your browser opens it | Nothing from the app |

The app keeps on the phone: the Samsung certificate it made, the key a Fire TV knows it by, and the LG session
token. Your phone's own backup may include them. A copy of the LG session token is on the TV, where Tailfin
uses it to extend Developer Mode.

Logins to Tailscale and Jellyfin happen on the TV or in your browser. The phone app never sees them.
