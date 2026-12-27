#!/usr/bin/env python3
"""Assembles dist/Tailfin-<version>.wgt from the parts that build.sh built.

The package is a Tizen "hybrid": a web app under res/wgt/ and a .NET service in
bin/, in one file. It is left unsigned, because every TV needs a signature made
for its own device id. Apps2Samsung or Tizen Studio adds it at install time.

Usage: tools/package.py <version> <jellyfin-web directory> <engine arch>...
"""
import json
import pathlib
import sys
import xml.etree.ElementTree as ET
import zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
PROXY = "http://127.0.0.1:18096"  # proxyAddr in engine/main.go

# As in jellyfin-tizen's gulpfile.
CSP = ("default-src * 'self' 'unsafe-inline' 'unsafe-eval' blob: data: gap: file: "
       "filesystem: ws: wss:;")

RUNTIMECONFIG = {"runtimeOptions": {
    "tfm": "netcoreapp3.1",
    "framework": {"name": "Microsoft.NETCore.App", "version": "3.1.0"}}}


def replace_once(text, old, new):
    if text.count(old) != 1:
        sys.exit(f"package.py: expected {old!r} once, found it {text.count(old)} times")
    return text.replace(old, new)


def jellyfin_index(html):
    """Adds to Jellyfin's page what jellyfin-tizen adds, plus the engine watch."""
    html = replace_once(html, "</head>",
                        f'<meta http-equiv="Content-Security-Policy" content="{CSP}"></head>')
    scripts = ("<script src=\"$WEBAPIS/webapis/webapis.js\"></script>"
               "<script>window.appMode='cordova';</script>"
               "<script src=\"../engine.js\"></script>"
               "<script>TailfinEngine.watch();</script>"
               "<script defer src=\"../tizen.js\"></script>")
    # Before the first deferred script, so that tizen.js runs before Jellyfin.
    first = '<script defer="defer" src="runtime.bundle.js'
    return replace_once(html, first, scripts + first)


def main():
    version, web_dir, arches = sys.argv[1], pathlib.Path(sys.argv[2]), sys.argv[3:]
    files = {}  # name in the package -> bytes

    config = (ROOT / "web/config.xml").read_text().replace("@VERSION@", version).encode()
    manifest = (ROOT / "service/tizen-manifest.xml").read_text().replace("@VERSION@", version).encode()
    ET.fromstring(config), ET.fromstring(manifest)
    files["config.xml"] = files["res/wgt/config.xml"] = config
    files["tizen-manifest.xml"] = manifest

    files["bin/Engine.dll"] = (ROOT / "build/service/Engine.dll").read_bytes()
    files["bin/Engine.runtimeconfig.json"] = json.dumps(RUNTIMECONFIG, indent=2).encode()
    for arch in arches:
        files[f"res/engine/engine-{arch}"] = (ROOT / f"build/engine/engine-{arch}").read_bytes()

    for name in ("index.html", "setup.css", "setup.js", "engine.js", "tizen.js", "tizen.js.LICENSE", "icon.png"):
        files[f"res/wgt/{name}"] = (ROOT / "web" / name).read_bytes()

    # The licences ask for their text to come with the program.
    files["licenses/engine.txt"] = (ROOT / "build/engine/LICENSES.txt").read_bytes()
    files["licenses/jellyfin-web.txt"] = (ROOT / "web/jellyfin-web.LICENSE").read_bytes()

    for path in sorted(web_dir.rglob("*")):
        if path.is_file():
            files[f"res/wgt/www/{path.relative_to(web_dir).as_posix()}"] = path.read_bytes()
    index = "res/wgt/www/index.html"
    files[index] = jellyfin_index(files[index].decode()).encode()
    web_config = json.loads(files["res/wgt/www/config.json"])
    web_config["servers"] = [PROXY]
    files["res/wgt/www/config.json"] = json.dumps(web_config, indent=2).encode()

    out = ROOT / "dist" / f"Tailfin-{version}.wgt"
    out.parent.mkdir(exist_ok=True)
    dirs = {"shared/", "shared/res/"}
    for name in files:
        parts = name.split("/")[:-1]
        dirs.update("/".join(parts[:i + 1]) + "/" for i in range(len(parts)))
    with zipfile.ZipFile(out, "w") as z:
        for name in sorted(dirs) + sorted(files):
            info = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0))
            info.create_system = 3  # Unix, so the modes below count
            if name.endswith("/"):
                info.external_attr = (0o40755 << 16) | 0x10
                z.writestr(info, b"")
            else:
                info.external_attr = 0o100755 << 16
                z.writestr(info, files[name], zipfile.ZIP_DEFLATED)
    print(f"{out.relative_to(ROOT)}: {out.stat().st_size / 1e6:.1f} MB, {len(files)} files")


if __name__ == "__main__":
    main()
