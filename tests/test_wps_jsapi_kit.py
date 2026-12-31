"""Verify the portable JSAPI kit without a WPS installation or user profile."""

import contextlib
import io
import json
import os
import runpy
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
from xml.etree import ElementTree as ET
from zipfile import ZipFile

TESTS = Path(__file__).resolve().parent
PREPARE = TESTS / "prepare-wps-jsapi-smoke.py"
PLUGIN = "DtJsapiSmoke_1.0.0"


class WpsJsapiKit(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="dt kit 测试 ")
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.kit = self.root / "DtJsapiSmoke.zip"
        self.launch(PREPARE, "--bundle", self.kit)

    def launch(self, script, *args):
        result = subprocess.run(
            [sys.executable, "-X", "utf8", script, *args], cwd=self.root,
            capture_output=True, encoding="utf-8", timeout=30,
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        return Path(result.stdout.strip()).resolve()

    def test_archive_and_fixtures(self):
        with ZipFile(self.kit) as archive:
            self.assertEqual(set(archive.namelist()), {
                "__main__.py", "README.md", "wps-js/wps-translate-adapter.js", "tests/wps-jsapi-smoke.js",
                "core/src/bridge/host-bridge.js",
            })
            self.assertIsNone(archive.testzip())
            archive.extractall(self.root / "unpacked")
        scripts = (PREPARE, self.kit, self.root / "unpacked/__main__.py")
        labs = {self.launch(script, self.root) for script in scripts}
        self.assertEqual(len(labs), len(scripts))
        for lab in labs:
            self.assertEqual(lab.parent, self.root)
            for side in "AB":
                with ZipFile(lab / side / "fixture.docx") as doc:
                    content_types = ET.fromstring(doc.read("[Content_Types].xml"))
                    self.assertIn("/word/document.xml", [item.get("PartName") for item in content_types])
                    rels = ET.fromstring(doc.read("_rels/.rels"))
                    self.assertEqual(rels[0].get("Target"), "word/document.xml")
                    xml = ET.fromstring(doc.read("word/document.xml"))
                    self.assertEqual([e.text for e in xml.iter() if e.tag.endswith("}t")],
                                     ["Heading " + side, "Left " + side, "Right " + side])
                    self.assertEqual(sum(e.tag.endswith("}tc") for e in xml.iter()), 2)
            addons = lab / "jsaddons"
            registration = ET.parse(addons / "publish.xml").getroot()
            self.assertEqual(len(registration), 1)
            self.assertEqual(registration[0].get("name") + "_" + registration[0].get("version"), PLUGIN)
            plugin = addons / PLUGIN
            self.assertIn('src="test.js"', (plugin / "index.html").read_text(encoding="utf-8"))
            ribbon = ET.parse(plugin / "ribbon.xml")
            self.assertEqual([e.get("onAction") for e in ribbon.iter() if e.get("onAction")],
                             ["TestNative", "TestWithoutDocID"])
            payload = (plugin / "test.js").read_text(encoding="utf-8")
            self.assertIn("var fixtureRoot = " + json.dumps(lab.as_posix()) + ";", payload)
            for name in ("wps-js/wps-translate-adapter.js", "core/src/bridge/host-bridge.js", "tests/wps-jsapi-smoke.js"):
                self.assertIn((TESTS.parent / name).read_text(encoding="utf-8"), payload)

    def test_no_overwrite(self):
        self.kit.write_bytes(b"keep existing file")
        result = subprocess.run([sys.executable, PREPARE, "--bundle", self.kit], cwd=self.root,
                                capture_output=True, timeout=30)
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(self.kit.read_bytes(), b"keep existing file")

    def test_stage_only_in_empty_test_profiles(self):
        # Run only against a fake home. Changing sys.platform tests path selection,
        # not the actual behavior of macOS or Linux WPS.
        for platform, folder in (
            ("darwin", "Library/Containers/com.kingsoft.wpsoffice.mac/Data/.kingsoft/wps"),
            ("linux", ".local/share/Kingsoft/wps"),
        ):
            home = self.root / platform
            home.mkdir()
            target = home / folder / "jsaddons"
            with self.subTest(platform=platform), patch.object(Path, "home", return_value=home), \
                    patch.object(sys, "platform", platform), \
                    patch.object(sys, "argv", [str(self.kit), "--stage", str(home)]), \
                    contextlib.redirect_stdout(io.StringIO()) as stdout, \
                    contextlib.redirect_stderr(io.StringIO()) as stderr:
                runpy.run_path(str(self.kit), run_name="__main__")
                lab = Path(stdout.getvalue().strip())
                self.assertEqual((target / PLUGIN / "test.js").read_bytes(),
                                 (lab / "jsaddons" / PLUGIN / "test.js").read_bytes())
                registration = target / "publish.xml"
                registration.write_bytes(b"preserve existing profile")
                with self.assertRaises(SystemExit) as error:
                    runpy.run_path(str(self.kit), run_name="__main__")
                self.assertEqual(error.exception.code, 1)
                self.assertIn("已有 jsaddons", stderr.getvalue())
                self.assertEqual(registration.read_bytes(), b"preserve existing profile")
                self.assertEqual(list(home.glob("dt-jsapi-*")), [lab])

    def test_generated_plugin_with_mock_wps(self):
        lab = self.launch(self.kit, self.root)
        subprocess.run(["node", TESTS / "wps-jsapi-host.cjs", lab / "jsaddons" / PLUGIN / "test.js"],
                       cwd=self.root, check=True, timeout=30)

    @unittest.skipUnless(os.name == "posix", "Uses native POSIX symlinks")
    def test_stage_rejects_links(self):
        outside = self.root / "outside"
        outside.mkdir()
        for leaf in (False, True):
            home = self.root / ("linked-target" if leaf else "linked-parent")
            base = home / ".local/share/Kingsoft/wps"
            link = base / "jsaddons" if leaf else base
            link.parent.mkdir(parents=True)
            link.symlink_to(outside / "missing" if leaf else outside, target_is_directory=True)
            with self.subTest(leaf=leaf), patch.object(Path, "home", return_value=home), \
                    patch.object(sys, "platform", "linux"), \
                    patch.object(sys, "argv", [str(self.kit), "--stage", str(home)]), \
                    contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as error:
                    runpy.run_path(str(self.kit), run_name="__main__")
                self.assertEqual(error.exception.code, 1)
                self.assertEqual(list(outside.iterdir()), [])
                self.assertEqual(list(home.glob("dt-jsapi-*")), [])


if __name__ == "__main__":
    unittest.main()
