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
PROFILES = {
    "darwin": "Library/Containers/com.kingsoft.wpsoffice.mac/Data/.kingsoft/wps",
    "linux": ".local/share/Kingsoft/wps",
}
SCRIPTS = (
    "wps-js/wps-translate-adapter.js", "core/src/bridge/host-bridge.js", "tests/wps-jsapi-smoke.js",
    "core/src/engine/crypto-sign.js", "core/src/engine/smart-skip.js", "core/src/engine/inline-tags.js",
    "core/src/engine/glossary.js", "core/src/engine/chunker.js", "core/src/providers/providers.js",
    "core/src/engine/translator-queue.js",
)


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
        second = self.launch(PREPARE, "--bundle", self.root / "repeat.zip")
        self.assertEqual(second.read_bytes(), self.kit.read_bytes())
        with ZipFile(self.kit) as archive:
            sources = {"__main__.py": PREPARE, "README.md": TESTS.parent / "docs/wps-jsapi-smoke.md"}
            sources.update({name: TESTS.parent / name for name in (*SCRIPTS, "tests/wps-jsapi-host.cjs")})
            self.assertCountEqual(archive.namelist(), sources)
            self.assertIsNone(archive.testzip())
            for name, source in sources.items():
                entry = archive.getinfo(name)
                self.assertEqual((entry.create_system, entry.external_attr >> 16), (3, 0o100644))
                self.assertEqual(archive.read(name), source.read_text(encoding="utf-8").encode("utf-8"))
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
            self.assertNotIn("node:test", payload)
            for name in SCRIPTS:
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
        for platform, folder in PROFILES.items():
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

    @unittest.skipUnless(sys.platform in PROFILES, "Requires macOS or Linux")
    def test_native_stage_in_temporary_home(self):
        # Use the ZIP's normal entry point and the runner's actual platform.
        home = self.root / "test home [离线]"
        home.mkdir()
        with patch.dict(os.environ, HOME=str(home)):
            self.assertEqual(Path.home().resolve(), home)
            lab = self.launch(self.kit, "--stage", home)
        self.assertEqual(lab.parent, home)
        target = home / PROFILES[sys.platform] / "jsaddons"
        for name in ("publish.xml", PLUGIN + "/ribbon.xml", PLUGIN + "/test.js", PLUGIN + "/index.html"):
            self.assertEqual((target / name).read_bytes(), (lab / "jsaddons" / name).read_bytes())

    def run_check(self, script, *extra, node=True, expected=0):
        home = self.root / "self test [临时]"
        home.mkdir(exist_ok=True)
        env = dict(os.environ, HOME=str(home), USERPROFILE=str(home), TMPDIR=str(home),
                   TMP=str(home), TEMP=str(home))
        if not node:
            env["PATH"] = str(home)
        result = subprocess.run(
            [sys.executable, "-B", "-X", "utf8", script, "--self-test", *extra],
            env=env, cwd=self.root, capture_output=True, encoding="utf-8", timeout=75,
        )
        self.assertEqual(result.returncode, expected, result.stdout + result.stderr)
        self.assertEqual(list(home.iterdir()), [], "The self-test must not stage add-ins or leave test files")
        if expected:
            self.assertNotIn("[PASS] JSAPI", result.stdout)
        else:
            self.assertIn("[PASS] JSAPI", result.stdout)
        return result

    def test_generated_plugin_with_mock_wps(self):
        with ZipFile(self.kit) as package:
            package.extractall(self.root / "unpacked")
        for script in (PREPARE, self.kit, self.root / "unpacked/__main__.py"):
            with self.subTest(script=script):
                self.run_check(script)

    def test_self_test_is_separate_from_installation(self):
        for args in (("--stage",), (str(self.root),)):
            self.run_check(self.kit, *args, expected=2)
        missing = self.run_check(self.kit, node=False, expected=1)
        self.assertIn("Node.js", missing.stderr)
        # Ordinary fixture generation must remain available without Node.
        with patch.dict(os.environ, PATH=str(self.root)):
            self.assertTrue(self.launch(self.kit, self.root).is_dir())

    def test_incomplete_or_broken_queue_cannot_pass_self_test(self):
        target = "core/src/engine/translator-queue.js"
        for name, content in (("missing", None), ("broken", b"throw new Error('broken queue');")):
            bad = self.root / (name + ".zip")
            with ZipFile(self.kit) as src, ZipFile(bad, "x") as dst:
                for entry in src.namelist():
                    if entry != target:
                        dst.writestr(entry, src.read(entry))
                    elif content is not None:
                        dst.writestr(entry, content)
            result = self.run_check(bad, expected=1)
            self.assertIn("缺少文件" if content is None else "模拟自检失败", result.stderr)

    def test_empty_mock_cannot_claim_success(self):
        with ZipFile(self.kit) as package:
            package.extractall(self.root / "unpacked")
        (self.root / "unpacked/tests/wps-jsapi-host.cjs").write_bytes(b"")
        result = self.run_check(self.root / "unpacked/__main__.py", expected=1)
        self.assertIn("模拟自检失败", result.stderr)

    def test_incomplete_layout_coverage_cannot_claim_success(self):
        with ZipFile(self.kit) as package:
            package.extractall(self.root / "unpacked")
        mock = self.root / "unpacked/tests/wps-jsapi-host.cjs"
        code = mock.read_text(encoding="utf-8")
        self.assertEqual(code.count("mask < 16"), 1)
        mock.write_text(code.replace("mask < 16", "mask < 15"), encoding="utf-8")
        result = self.run_check(self.root / "unpacked/__main__.py", expected=1)
        self.assertIn("模拟自检失败", result.stderr)

    @unittest.skipUnless(os.name == "posix", "Uses native POSIX symlinks")
    def test_stage_rejects_links(self):
        outside = self.root / "outside"
        outside.mkdir()
        for platform, leaf in ((name, leaf) for name in PROFILES for leaf in (False, True)):
            home = self.root / platform / ("linked-target" if leaf else "linked-parent")
            base = home / PROFILES[platform]
            link = base / "jsaddons" if leaf else base
            link.parent.mkdir(parents=True)
            link.symlink_to(outside / "missing" if leaf else outside, target_is_directory=True)
            with self.subTest(platform=platform, leaf=leaf), patch.object(Path, "home", return_value=home), \
                    patch.object(sys, "platform", platform), \
                    patch.object(sys, "argv", [str(self.kit), "--stage", str(home)]), \
                    contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as error:
                    runpy.run_path(str(self.kit), run_name="__main__")
                self.assertEqual(error.exception.code, 1)
                self.assertEqual(list(outside.iterdir()), [])
                self.assertEqual(list(home.glob("dt-jsapi-*")), [])


if __name__ == "__main__":
    unittest.main()
