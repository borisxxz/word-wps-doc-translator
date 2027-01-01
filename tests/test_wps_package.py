"""Offline tests for the production WPS ZIP. Never use the actual WPS profile."""

import os
import re
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
from xml.etree import ElementTree as ET
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "installers"))
import wps_js as package


def snapshot(root):
    return {p.relative_to(root): p.read_bytes() for p in root.rglob("*") if p.is_file()}


class ProductionPackage(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="dt package [验证] ")
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.zip = self.root / "product.zip"
        self.files = package.payload(ROOT)

    def test_portable_archive(self):
        package.bundle(ROOT, self.zip, False)
        second = self.root / "second.zip"
        package.bundle(ROOT, second, False)
        with self.assertRaises(FileExistsError):
            package.bundle(ROOT, second, False)
        self.assertEqual(self.zip.read_bytes(), second.read_bytes())
        expected = {"README.md", "LICENSE", "installers/wps_js.py",
                    "installers/install-wps-js.sh", "installers/uninstall-wps-js.sh"}
        expected.update((package.DIST / name).as_posix() for name in self.files)
        self.assertEqual(len(expected), 23)
        with ZipFile(self.zip) as z:
            self.assertIsNone(z.testzip())
            self.assertCountEqual(z.namelist(), expected)
            for name in z.namelist():
                self.assertNotIn(b"\r\n", z.read(name))
                self.assertEqual(z.getinfo(name).external_attr >> 16, 0o100755 if name.endswith(".sh") else 0o100644)
            z.extractall(self.root)
        self.assertEqual(package.payload(self.root), self.files)
        for name in ("taskpane.html", "index.html"):
            for link in re.findall(r'(?:src|href)="([^"]+)"', self.files[name]):
                if not link.startswith(("https:", "http:", "#", "data:")):
                    self.assertIn(link, self.files)
        self.assertEqual(self.files["taskpane.html"].count('src="wps-translate-adapter.js"'), 1)
        (self.root / package.DIST / "main.js").unlink()
        with self.assertRaisesRegex(ValueError, "main.js"):
            package.payload(self.root)

    def test_check_build_rejects_mismatch_without_creating_zip(self):
        with patch.object(package, "read_text", wraps=package.read_text) as read:
            def changed(path):
                if path == ROOT / package.DIST / "main.js":
                    return "different"
                if ROOT / package.DIST in path.parents:
                    return self.files[path.relative_to(ROOT / package.DIST).as_posix()]
                return path.read_text(encoding="utf-8")
            read.side_effect = changed
            with self.assertRaisesRegex(ValueError, "Mismatch"):
                package.bundle(ROOT, self.zip, True)
        self.assertFalse(self.zip.exists())

    def test_repeated_install_and_uninstall_preserve_other_entries_and_files(self):
        for platform, relative in package.PROFILES.items():
            home = self.root / platform
            addons = home / relative
            target = addons / package.PLUGIN
            publish = addons / "publish.xml"
            package.update_profile(home, platform, None)
            self.assertFalse(addons.exists())
            target.mkdir(parents=True)
            (target / "personal.txt").write_bytes(b"keep me")
            (target / "main.js").write_bytes(b"old version")
            publish.write_bytes(b"""<jsplugins preferred="other">
              <!--keep--><jsplugin name="Other" type="wps" url="other" />
              <jsplugin name='DocTranslator' version='1.0.0'></jsplugin>
              <jsplugin name="DocTranslator" version="1.0.0" type="wps"/>
              <jsplugin name="DocTranslator" version="1.0.0" type="et"/>
              <jsplugin name="DocTranslator" version="2.0.0" type="wps"/>
            </jsplugins>""")
            with self.subTest(platform=platform):
                package.update_profile(home, platform, self.files)
                first = snapshot(home)
                package.update_profile(home, platform, self.files)
                self.assertEqual(snapshot(home), first)
                self.assertEqual((target / "main.js").read_text(encoding="utf8"), self.files["main.js"])
                root = ET.parse(publish).getroot()
                self.assertEqual(root.get("preferred"), "other")
                self.assertEqual(len(root), 4)
                self.assertEqual(root[1].attrib, dict(name="DocTranslator", version="1.0.0", type="wps",
                                                      url="file://", enable="enable_dev"))
                package.update_profile(home, platform, None)
                last = snapshot(home)
                package.update_profile(home, platform, None)
                self.assertEqual(snapshot(home), last)
                self.assertEqual(snapshot(target), {Path("personal.txt"): b"keep me"})
                self.assertIn(b"<!--keep-->", publish.read_bytes())
                self.assertEqual([n.attrib for n in ET.parse(publish).getroot()],
                                 [root[i].attrib for i in (0, 2, 3)])

    def test_bad_xml_stops_before_changing_files(self):
        home = self.root / "profile"
        addons = home / package.PROFILES["darwin"]
        target = addons / package.PLUGIN
        target.mkdir(parents=True)
        (target / "main.js").write_bytes(b"old version")
        for xml in (b"", b"<jsplugins><jsplugin name='Other'/>", b"<other/>",
                    b"<!DOCTYPE jsplugins><jsplugins/>", b'<jsplugins xmlns="other"/>'):
            (addons / "publish.xml").write_bytes(xml)
            before = snapshot(home)
            for files in (self.files, None):
                with self.subTest(xml=xml, installing=bool(files)), self.assertRaisesRegex(ValueError, "publish.xml"):
                    package.update_profile(home, "darwin", files)
                self.assertEqual(snapshot(home), before)

    def test_failed_publication_rolls_back_install_and_removal(self):
        home = self.root / "profile"
        addons = home / package.PROFILES["linux"]
        addons.mkdir(parents=True)
        publish = addons / "publish.xml"
        publish.write_bytes(b"<jsplugins><jsplugin name='Other'/></jsplugins>")
        real_replace = os.replace

        def fail_registration(source, dest):
            if dest == publish and source.name == "new":
                raise PermissionError("simulated publish failure")
            real_replace(source, dest)

        for files in (self.files, None):
            if files is None:
                package.update_profile(home, "linux", self.files)
            before = snapshot(home)
            with patch.object(os, "replace", fail_registration), self.assertRaises(PermissionError):
                package.update_profile(home, "linux", files)
            self.assertEqual(snapshot(home), before)
            self.assertEqual(list(addons.glob(".dt-stage-*")), [])

    def test_interrupted_upgrade_preserves_the_previous_version(self):
        home = self.root / "upgrade"
        target = package.update_profile(home, "darwin", self.files)
        (target / "index.html").write_bytes(b"previous index")
        (target / "main.js").write_bytes(b"previous code")
        before = snapshot(home)
        real_replace = os.replace

        def fail_second_write(source, dest):
            if source.name == "new" and dest == target / "main.js":
                raise PermissionError("simulated update failure")
            real_replace(source, dest)

        with patch.object(os, "replace", fail_second_write), self.assertRaises(PermissionError):
            package.update_profile(home, "darwin", self.files)
        self.assertEqual(snapshot(home), before)

    @unittest.skipUnless(os.name == "posix", "Requires native symlinks")
    def test_profile_links_cannot_redirect_writes(self):
        outside = self.root / "other"
        outside.mkdir()
        (outside / "main.js").write_bytes(b"keep this")
        before = snapshot(outside)
        for name in ("publish.xml", package.PLUGIN, package.PLUGIN + "/core", package.PLUGIN + "/main.js"):
            home = self.root / ("linked-" + name.replace("/", "-"))
            link = home / package.PROFILES["linux"] / name
            link.parent.mkdir(parents=True)
            link.symlink_to(outside / "main.js" if name.endswith((".js", ".xml")) else outside)
            for files in (self.files, None):
                with self.subTest(name=name), self.assertRaisesRegex(ValueError, "Unsafe"):
                    package.update_profile(home, "linux", files)
                self.assertEqual(snapshot(outside), before)

    @unittest.skipUnless(sys.platform in package.PROFILES, "Requires macOS or Linux")
    def test_extracted_shell_commands_in_temporary_home(self):
        home = self.root / "empty profile"
        home.mkdir()
        with patch.dict(os.environ, HOME=str(home)):
            self.assertEqual(Path.home().resolve(), home)
            subprocess.run([sys.executable, "-B", ROOT / "installers/wps_js.py", "--bundle", self.zip],
                           cwd=self.root, check=True, capture_output=True, timeout=30)
            with ZipFile(self.zip) as z:
                z.extractall(self.root)
            addons = home / package.PROFILES[sys.platform]
            target = addons / package.PLUGIN
            for command in ("install", "uninstall"):
                script = self.root / "installers" / (command + "-wps-js.sh")
                result = subprocess.run(["bash", script], cwd=home, capture_output=True, timeout=30)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertEqual(len(ET.parse(addons / "publish.xml").getroot()), int(command == "install"))
                if command == "install":
                    self.assertEqual(snapshot(target), {Path(k): v.encode("utf-8") for k, v in self.files.items()})
                else:
                    self.assertFalse(target.exists())


if __name__ == "__main__":
    unittest.main()
