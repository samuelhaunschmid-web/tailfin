#!/usr/bin/env python3
"""Assembles the TV packages in dist/ from the parts that build.sh built.

Tailfin-<version>.wgt, for Samsung, is a Tizen "hybrid": a web app under
res/wgt/ and a .NET service in bin/, in one file. It is left unsigned, because
every TV needs a signature made for its own device id. The phone app adds it at
install time.

Tailfin-<version>.ipk, for LG, holds a web app and a Node.js service, which
also carries Jellyfin's web client. LG's Developer Mode needs no signature.

Usage: tools/package.py <version> <jellyfin-web directory> <engine arch>...
"""
import gzip
import io
import json
import pathlib
import sys
import tarfile
import xml.etree.ElementTree as ET
import zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
PROXY = "http://127.0.0.1:18096"  # proxyAddr in engine/main.go

MTIME = 1767225600  # 2026-01-01, so that equal contents give equal files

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


def jellyfin_index(html, head, scripts):
    html = replace_once(html, "</head>", head + "</head>")
    # Before the first deferred script, so that the adapter runs before Jellyfin.
    first = '<script defer="defer" src="runtime.bundle.js'
    return replace_once(html, first, scripts + first)


def jellyfin_web(web_dir, head, scripts):
    """Jellyfin's web client, set up to use the engine: name -> bytes."""
    files = {p.relative_to(web_dir).as_posix(): p.read_bytes()
             for p in sorted(web_dir.rglob("*")) if p.is_file()}
    files["index.html"] = jellyfin_index(files["index.html"].decode(), head, scripts).encode()
    config = json.loads(files["config.json"])
    config["servers"] = [PROXY]
    files["config.json"] = json.dumps(config, indent=2).encode()
    return files


def licenses():
    """The licences ask for their text to come with the program."""
    return {
        "licenses/tailfin.txt": (ROOT / "LICENSE").read_bytes(),
        "licenses/engine.txt": (ROOT / "build/engine/LICENSES.txt").read_bytes(),
        "licenses/jellyfin-web.txt": (ROOT / "web/jellyfin-web.LICENSE").read_bytes(),
    }


def report(out, files):
    print(f"{out.relative_to(ROOT)}: {out.stat().st_size / 1e6:.1f} MB, {len(files)} files")


def samsung(version, web_dir, arches):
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

    files.update(licenses())

    # What jellyfin-tizen adds, plus the engine watch.
    www = jellyfin_web(
        web_dir,
        f'<meta http-equiv="Content-Security-Policy" content="{CSP}">',
        "<script src=\"$WEBAPIS/webapis/webapis.js\"></script>"
        "<script>window.appMode='cordova';</script>"
        "<script src=\"../engine.js\"></script>"
        "<script>TailfinEngine.watch();</script>"
        "<script defer src=\"../tizen.js\"></script>")
    files.update((f"res/wgt/www/{name}", data) for name, data in www.items())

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
    report(out, files)


def tar_gz(files):
    """files: name -> (mode, bytes)"""
    dirs = set()
    for name in files:
        parts = name.split("/")[:-1]
        dirs.update("/".join(parts[:i + 1]) for i in range(len(parts)))
    raw = io.BytesIO()
    with tarfile.open(fileobj=raw, mode="w", format=tarfile.GNU_FORMAT) as tar:
        for name in sorted(dirs):
            info = tarfile.TarInfo(name)
            info.type, info.mode, info.mtime = tarfile.DIRTYPE, 0o755, MTIME
            tar.addfile(info)
        for name, (mode, data) in sorted(files.items()):
            info = tarfile.TarInfo(name)
            info.size, info.mode, info.mtime = len(data), mode, MTIME
            tar.addfile(info, io.BytesIO(data))
    return gzip.compress(raw.getvalue(), mtime=MTIME)


def lg(version, web_dir, arches):
    app, service = "org.tailfin.app", "org.tailfin.app.service"
    app_dir, service_dir = f"usr/palm/applications/{app}", f"usr/palm/services/{service}"
    files = {}  # name in the package -> (mode, bytes)

    def text(path):
        return (ROOT / path).read_text().replace("@VERSION@", version).encode()

    def add(name, data, mode=0o644):
        files[name] = (mode, data)

    for name in ("index.html", "setup.css", "setup.js", "engine.js"):
        add(f"{app_dir}/{name}", (ROOT / "web" / name).read_bytes())
    for name in ("icon.png", "largeIcon.png"):
        add(f"{app_dir}/{name}", (ROOT / "webos/app" / name).read_bytes())
    add(f"{app_dir}/appinfo.json", text("webos/app/appinfo.json"))
    for name in ("package.json", "services.json", "service.js", "supervisor.js"):
        add(f"{service_dir}/{name}", text(f"webos/service/{name}"))
    for arch in arches:
        add(f"{service_dir}/bin/engine-{arch}", (ROOT / f"build/engine/engine-{arch}").read_bytes(), 0o755)
    for name, data in licenses().items():
        add(f"{service_dir}/{name}", data)

    www = jellyfin_web(
        web_dir, "<style>.layout-tv body::-webkit-scrollbar{display:none}</style>",
        "<script>window.appMode='cordova';</script>"
        "<script src=\"tailfin/webOSTV.js\"></script>"
        "<script src=\"tailfin/engine.js\"></script>"
        "<script>TailfinEngine.watch();</script>"
        "<script defer src=\"tailfin/webos.js\"></script>")
    www["tailfin/engine.js"] = (ROOT / "web/engine.js").read_bytes()
    for name in ("webOSTV.js", "webOSTV.LICENSE"):
        www[f"tailfin/{name}"] = (ROOT / "webos" / name).read_bytes()
    for name in ("webos.js", "webos.js.LICENSE"):
        www[f"tailfin/{name}"] = text(f"webos/{name}")
    for name, data in www.items():
        add(f"{service_dir}/web/{name}", data)

    add(f"usr/palm/packages/{app}/packageinfo.json", json.dumps(
        {"id": app, "version": version, "app": app, "services": [service]}, indent=2).encode())
    installed = sum(len(data) for _, data in files.values())
    control = (f"Package: {app}\nVersion: {version}\nSection: misc\nPriority: optional\n"
               f"Architecture: all\nInstalled-Size: {installed}\nMaintainer: Tailfin <nobody@example.com>\n"
               "Description: Jellyfin over Tailscale\nwebOS-Package-Format-Version: 2\n"
               "webOS-Packager-Version: x.y.x\n").encode()

    out = ROOT / "dist" / f"Tailfin-{version}.ipk"
    with open(out, "wb") as f:
        f.write(b"!<arch>\n")
        for name, data in (("debian-binary", b"2.0\n"),
                           ("control.tar.gz", tar_gz({"control": (0o644, control)})),
                           ("data.tar.gz", tar_gz(files))):
            f.write(f"{name:<16}{MTIME:<12}{0:<6}{0:<6}{100644:<8}{len(data):<10}`\n".encode())
            f.write(data + b"\n" * (len(data) % 2))
    report(out, files)


def main():
    version, web_dir, arches = sys.argv[1], pathlib.Path(sys.argv[2]), sys.argv[3:]
    samsung(version, web_dir, arches)
    lg(version, web_dir, arches)


if __name__ == "__main__":
    main()
