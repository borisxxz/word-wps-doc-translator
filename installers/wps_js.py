"""Build the production WPS JS package or update one macOS/Linux WPS profile."""

import argparse
import os
import stat
import sys
import tempfile
from pathlib import Path
from xml.dom import minidom
from xml.parsers.expat import ExpatError
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo


ROOT = Path(__file__).resolve().parents[1]
NAME = "DocTranslator"
VERSION = "1.0.0"  # WPS registration and directory name, independent of the release tag.
PLUGIN = NAME + "_" + VERSION
DIST = Path("dist/wps-js") / PLUGIN
PROFILES = {
    "darwin": "Library/Containers/com.kingsoft.wpsoffice.mac/Data/.kingsoft/wps/jsaddons",
    "linux": ".local/share/Kingsoft/wps/jsaddons",
}
# Never bundle a directory wholesale or remove files outside this list.
HOST = ("index.html", "main.js", "proxy.mjs", "ribbon.xml", "wps-translate-adapter.js")
CORE = (
    "core/src/bridge/host-bridge.js", "core/src/engine/chunker.js",
    "core/src/engine/crypto-sign.js", "core/src/engine/glossary.js",
    "core/src/engine/inline-tags.js", "core/src/engine/smart-skip.js",
    "core/src/engine/translator-queue.js", "core/src/i18n/messages.js",
    "core/src/providers/providers.js", "core/ui/app.js", "core/ui/index.html", "core/ui/styles.css",
)
FILES = HOST + CORE + ("taskpane.html",)
SCRIPTS = ("installers/install-wps-js.sh", "installers/uninstall-wps-js.sh", "installers/wps_js.py")


def read_text(path):
    if path.is_symlink() or not path.is_file():
        raise ValueError(f"Missing or linked package file: {path.name}")
    return path.read_text(encoding="utf-8")


def payload(root):
    # The archive contains the production tree. A checkout can also be used
    # directly on a Mac or Linux machine without building the Windows DLLs.
    if not (root / "core").is_dir():
        return {name: read_text(root / DIST / name) for name in FILES}
    files = {name: read_text(root / "wps-js" / name) for name in HOST}
    files.update({name: read_text(root / name) for name in CORE})
    page = files["core/ui/index.html"]
    for before, after in (
        ('href="styles.css"', 'href="core/ui/styles.css"'),
        ('src="../src/', 'src="core/src/'),
        ('src="app.js"', 'src="core/ui/app.js"'),
        ("<!-- Optional WPS JSAPI host adapter when running inside WPS JSAPI -->",
         '<script src="wps-translate-adapter.js"></script>'),
    ):
        if before not in page:
            raise ValueError(f"Check taskpane template, missing {before}")
        page = page.replace(before, after)
    files["taskpane.html"] = page
    return files


def bundle(root, output, check_build):
    if not (root / "core").is_dir():
        raise ValueError("Build the ZIP from a source checkout.")
    files = payload(root)
    if check_build:
        for name, data in files.items():
            if read_text(root / DIST / name) != data:
                raise ValueError(f"Mismatch with build.ps1 output: {name}")
    entries = {"LICENSE": read_text(root / "LICENSE"), "README.md": read_text(root / "docs/wps-js-package.md")}
    entries.update({name: read_text(root / name) for name in SCRIPTS})
    entries.update({(DIST / name).as_posix(): data for name, data in files.items()})
    with ZipFile(output, "x") as archive:
        for name, text in entries.items():
            entry = ZipInfo(name)
            entry.create_system = 3
            entry.external_attr = (0o100755 if name.endswith(".sh") else 0o100644) << 16
            archive.writestr(entry, text.encode("utf-8"), compress_type=ZIP_DEFLATED)


def registration(original, install):
    if original is None and not install:
        return None
    # Invalid XML must never cause other add-ins to be discarded.
    try:
        doc = minidom.parseString(original if original is not None else b"<jsplugins/>")
    except ExpatError as exc:
        raise ValueError("Invalid publish.xml. The existing profile was not modified.") from exc
    root = doc.documentElement
    if doc.doctype or root.tagName != "jsplugins" or root.namespaceURI:
        raise ValueError("Unsupported publish.xml. The existing profile was not modified.")
    matches = [node for node in root.childNodes if node.nodeType == node.ELEMENT_NODE
               and node.tagName == "jsplugin" and not node.namespaceURI and node.getAttribute("name") == NAME
               and node.getAttribute("type") in ("", "wps") and node.getAttribute("version") == VERSION]
    if not install and not matches:
        return original
    if install:
        node = matches.pop(0) if matches else root.appendChild(doc.createElement("jsplugin"))
        for key, value in (("name", NAME), ("version", VERSION), ("type", "wps"),
                           ("url", "file://"), ("enable", "enable_dev")):
            node.setAttribute(key, value)
    for node in matches:
        root.removeChild(node)
    return doc.toxml(encoding="utf-8")


def update_profile(home, platform, files):
    if platform not in PROFILES:
        raise ValueError("This installer supports macOS and Linux WPS.")
    if not home.is_absolute() or home.parent == home:
        raise ValueError("Expected a user home directory.")
    addons = home.resolve() / PROFILES[platform]
    target = addons / PLUGIN
    publish = addons / "publish.xml"
    # Validate every destination, including nonexistent leaves below symlinks,
    # before touching the current registration or any installed file.
    paths = [target / name for name in FILES]
    for path in [publish, *paths]:
        if path.is_symlink() or path.resolve() != path or (path.exists() and not path.is_file()):
            raise ValueError(f"Unsafe WPS profile path: {path.name}")
    installing = files is not None
    original = publish.read_bytes() if publish.exists() else None
    xml = registration(original, installing)
    changes = {target / name: files[name].encode("utf-8") if installing else None for name in FILES}
    if xml != original:
        changes[publish] = xml  # Publish only after all resources are ready.
    if not installing and not addons.exists():
        return target
    directories = {target / parent for name in FILES for parent in Path(name).parents}
    if installing:
        directories = {path for path in directories if not path.exists()}
    addons.mkdir(parents=True, exist_ok=True)
    # Keep backups on the same filesystem. Replace only known files, leaving
    # unrelated plug-ins and additional files in our directory alone.
    with tempfile.TemporaryDirectory(dir=addons, prefix=".dt-stage-") as tmp:
        undo = []
        try:
            for i, (path, data) in enumerate(changes.items()):
                if data is None and not path.exists():
                    continue
                if path == publish and (path.read_bytes() if path.exists() else None) != original:
                    raise ValueError("publish.xml changed while updating the add-in.")
                new = Path(tmp) / "new"
                if data is not None:
                    path.parent.mkdir(parents=True, exist_ok=True)
                    new.write_bytes(data)
                    if path.exists():
                        new.chmod(stat.S_IMODE(path.stat().st_mode))
                if path == publish:
                    os.replace(new, publish)
                    break
                backup = Path(tmp) / str(i) if path.exists() else None
                if backup is not None:
                    os.replace(path, backup)
                undo.append((path, backup))
                if data is not None:
                    os.replace(new, path)
        except BaseException:
            for path, backup in reversed(undo):
                if backup is not None:
                    os.replace(backup, path)
                elif path.exists():
                    path.unlink()
            raise
        finally:
            for parent in sorted(directories, key=lambda p: len(p.parts), reverse=True):
                try:
                    parent.rmdir()  # Only empty, managed directories.
                except OSError:
                    pass
    return target


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    modes = parser.add_mutually_exclusive_group(required=True)
    modes.add_argument("--bundle", type=Path, metavar="NEW.zip")
    modes.add_argument("--install", action="store_true")
    modes.add_argument("--uninstall", action="store_true")
    parser.add_argument("--check-build", action="store_true", help="Compare package files to build.ps1 output")
    args = parser.parse_args()
    if args.check_build and not args.bundle:
        parser.error("--check-build requires --bundle")
    try:
        if args.bundle:
            bundle(ROOT, args.bundle, args.check_build)
            print(args.bundle.resolve())
            return
        target = update_profile(Path.home(), sys.platform, payload(ROOT) if args.install else None)
        print("[OK]", "Installed" if args.install else "Uninstalled", target)
        if args.install:
            print(f'Optional local proxy: node "{target / "proxy.mjs"}"')
        print("Completely quit and restart WPS Office.")
    except (OSError, ValueError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
