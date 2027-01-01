"""Offline release tests. No GitHub, CNB, application or Office credentials required."""

import copy
import io
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
import urllib.error
from contextlib import ExitStack, redirect_stdout
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import mirror_release as mirror

TAG = "v2.0.1"
SHA = "a" * 40
OBJECT = "b" * 40
EXE = f"WordDocTranslator-Setup-{TAG}.exe"
REPO = "example/test"
BASE = f"/{REPO}/-/releases"
ID = "2138865749737758721"
PATH = f"{BASE}/{ID}"
ENV = {"CNB_EVENT": "tag_push", "CNB_REPO_SLUG": REPO, "CNB_BRANCH": TAG,
       "CNB_COMMIT": SHA, "CNB_TOKEN": "test-only"}


class Platforms:
    """Simulate the two release APIs, storage PUT and the public download URLs."""

    def __init__(self):
        self.files = {EXE: b"MZtest-binary"}
        self.checksum(b"\n")
        self.gh = {"tag_name": TAG, "draft": False, "prerelease": False, "assets": [
            {"name": name, "size": len(data), "digest": "sha256:" + mirror.digest(data),
             "state": "uploaded", "browser_download_url": f"https://github.com/{mirror.GITHUB}/releases/download/{TAG}/{name}"}
            for name, data in self.files.items()
        ]}
        self.tag = {"name": TAG, "target": OBJECT, "commit": {"sha": SHA}}
        self.latest = TAG
        self.release = None
        self.writes = []
        self.uploaded = {}
        self.replacement = None
        self.confirmation = None
        self.ref = OBJECT

    def checksum(self, ending):
        self.files[mirror.SUMS] = f"{mirror.digest(self.files[EXE])}  {EXE}".encode() + ending

    def request(self, url, *, method="GET", data=None, headers=None, missing_ok=False, redirects=()):
        if method != "GET":
            self.writes.append((method, url))
        if not url.startswith(mirror.API + "/"):
            if headers and "Authorization" in headers:
                raise AssertionError("CNB authentication escaped the CNB API")
            if url.startswith(f"https://api.github.com/repos/{mirror.GITHUB}/"):
                end = url.split(mirror.GITHUB + "/")[1]
                return json.dumps({
                    f"commits/refs/tags/{TAG}": {"sha": SHA},
                    f"releases/tags/{TAG}": self.gh,
                    f"git/ref/tags/{TAG}": {"object": {"sha": self.ref}},
                    "releases/latest": {"tag_name": self.latest},
                }[end]).encode()
            filename = url.split("/")[-1]
            if method == "GET" and url.startswith(f"https://github.com/{mirror.GITHUB}/releases/download/{TAG}/"):
                return self.files[filename]
            if method == "GET" and url.startswith(f"https://cnb.cool/{REPO}/-/releases/download/{TAG}/"):
                if self.release["draft"]:
                    raise AssertionError("Attempt to download draft")
                return self.replacement or self.uploaded[filename]
            if url == f"https://asset.cnb.cool/upload/{filename}" and method == "PUT":
                self.uploaded[filename] = data
                return b""
            raise AssertionError("Unexpected request")
        if headers["Authorization"] != "Bearer test-only":
            raise AssertionError("Unexpected authentication")
        path = url[len(mirror.API):]
        payload = json.loads(data) if data else {}
        return json.dumps(self.api(method, path, payload, missing_ok)).encode()

    def api(self, method, path, payload, missing_ok):
        if method == "GET":
            if path == f"/{REPO}/-/git/tags/{TAG}":
                return self.tag
            if path == f"{BASE}/tags/{TAG}" and missing_ok:
                return self.release if self.release and not self.release["draft"] else None
            if path == BASE + "?page=1&page_size=100":
                return [self.release] if self.release else []
            if path == PATH:
                return self.release
        if method == "POST":
            if path == BASE:
                if self.release or not payload["draft"] or payload["target_commitish"] != SHA or self.uploaded:
                    raise AssertionError("Invalid release creation")
                self.release = dict(payload, id=ID, tag_commitish="refs/tags/" + TAG, assets=[])
                return self.release
            if path == PATH + "/asset-upload-url":
                name = payload["asset_name"]
                if payload["overwrite"] or payload["ttl"] != 0 or payload["size"] != len(self.files[name]):
                    raise AssertionError("Invalid upload request")
                return {"upload_url": f"https://asset.cnb.cool/upload/{name}",
                        "verify_url": self.confirmation or f"{PATH}/asset-upload-confirmation/ticket/{name}"}
            if path.startswith(PATH + "/asset-upload-confirmation/ticket/") and path.endswith("?ttl=0"):
                name = path.split("?")[0].split("/")[-1]
                data = self.uploaded[name]
                self.release["assets"].append({"name": name, "size": len(data),
                                               "hash_algo": "sha256", "hash_value": mirror.digest(data)})
                return None
        if method == "PATCH" and path == PATH:
            if not self.release["draft"] or payload["draft"] or len(self.release["assets"]) != 2:
                raise AssertionError("Publication before both confirmations")
            self.release.update(payload)
            return None
        raise AssertionError("Unexpected CNB request")


class MirrorTests(unittest.TestCase):
    def setUp(self):
        contexts = ExitStack()
        self.addCleanup(contexts.close)
        self.platforms = Platforms()
        contexts.enter_context(patch.object(mirror, "request", self.platforms.request))
        contexts.enter_context(patch.dict(os.environ, ENV, clear=True))
        contexts.enter_context(redirect_stdout(io.StringIO()))

    def run_sync(self, *args):
        with patch.object(sys, "argv", ["mirror_release.py", *args]):
            mirror.main()

    def test_publish_verify_no_credentials_and_repeat_without_writes(self):
        p = self.platforms
        self.run_sync("publish")
        self.assertEqual(p.uploaded, p.files)
        self.assertFalse(p.release["draft"])
        self.assertEqual(p.release["make_latest"], "true")
        self.assertEqual(p.writes[-1], ("PATCH", mirror.API + PATH))
        p.writes.clear()
        with patch.dict(os.environ, {}, clear=True):
            self.run_sync("verify", "--repo", REPO, "--tag", TAG, "--commit", SHA)
        self.run_sync("publish")
        self.assertEqual(p.writes, [])

    def test_crlf_bytes_preserved_and_older_release_not_promoted(self):
        p = self.platforms
        p.checksum(b"\r\n")
        p.gh["assets"][1].update(size=len(p.files[mirror.SUMS]), digest="sha256:" + mirror.digest(p.files[mirror.SUMS]))
        p.latest = "v2.0.2"
        self.run_sync("publish")
        self.assertEqual(p.release["make_latest"], "false")
        self.assertEqual(p.uploaded[mirror.SUMS], p.files[mirror.SUMS])

    def test_resume_interrupted_draft_only_uploads_missing_attachment(self):
        p = self.platforms
        real_upload = mirror.upload

        def interrupted(path, name, data):
            if name == EXE:
                raise mirror.ReleaseError("interrupted")
            real_upload(path, name, data)

        with patch.object(mirror, "upload", interrupted), self.assertRaises(mirror.ReleaseError):
            self.run_sync("publish")
        self.assertTrue(p.release["draft"])
        self.assertEqual(set(p.uploaded), {mirror.SUMS})
        p.writes.clear()
        self.run_sync("publish")
        self.assertEqual([url for method, url in p.writes if method == "PUT"], ["https://asset.cnb.cool/upload/" + EXE])
        self.assertFalse(p.release["draft"])

    def test_repair_missing_public_file_preserves_release_and_matching_file(self):
        p = self.platforms
        self.run_sync("publish")
        p.release["assets"].pop()
        p.uploaded.pop(EXE)
        p.writes.clear()
        self.run_sync("publish")
        self.assertEqual(p.uploaded, p.files)
        self.assertEqual([method for method, _ in p.writes], ["POST", "PUT", "POST"])

    def test_cnb_conflicts_block_any_writes(self):
        p = self.platforms
        self.run_sync("publish")
        p.writes.clear()
        original = p.release
        for conflict in ("hash_value", "expired_at", "name", "unrelated draft", "duplicate", "prerelease"):
            with self.subTest(conflict=conflict):
                p.release = copy.deepcopy(original)
                if conflict == "unrelated draft":
                    p.release.update(draft=True, body="manual draft")
                elif conflict == "duplicate":
                    p.release["assets"].append(p.release["assets"][0])
                elif conflict == "prerelease":
                    p.release["prerelease"] = True
                else:
                    p.release["assets"][1][conflict] = "unexpected"
                    p.release["assets"].pop(0)
                with self.assertRaises(mirror.ReleaseError):
                    self.run_sync("publish")
                self.assertEqual(p.writes, [])

    def test_reject_bad_release_before_writing(self):
        p = self.platforms
        original = p.gh
        for issue in ("draft", "prerelease", "bad tag", "extra asset", "bad URL", "bad digest", "bad checksum"):
            with self.subTest(issue=issue):
                p.gh = copy.deepcopy(original)
                asset = p.gh["assets"][0]
                if issue in ("draft", "prerelease"):
                    p.gh[issue] = True
                elif issue == "bad tag":
                    p.gh["tag_name"] = "v9.9.9"
                elif issue == "extra asset":
                    p.gh["assets"].append(asset)
                elif issue == "bad URL":
                    asset["browser_download_url"] = "https://invalid.example/setup.exe"
                elif issue == "bad digest":
                    asset["digest"] = "sha256:" + "a"*64
                else:
                    p.files[mirror.SUMS] = b"0"*64 + f"  {EXE}\n".encode()
                    p.gh["assets"][1]["digest"] = "sha256:" + mirror.digest(p.files[mirror.SUMS])
                with self.assertRaises(mirror.ReleaseError):
                    self.run_sync("publish")
                self.assertEqual(p.writes, [])

    def test_bad_context_or_mismatched_tags(self):
        p = self.platforms
        for key, value in (("CNB_EVENT", "push"), ("CNB_TOKEN", ""), ("CNB_BRANCH", "v2.0.1-rc.1"),
                           ("CNB_BRANCH", "v2.0.1\n"),
                           ("CNB_COMMIT", "e"*40), ("CNB_REPO_SLUG", "test/../test")):
            with self.subTest(key=key), patch.dict(os.environ, {key: value}), self.assertRaises(mirror.ReleaseError):
                self.run_sync("publish")
        p.ref = "f"*40
        with self.assertRaisesRegex(mirror.ReleaseError, "tag objects"):
            self.run_sync("publish")
        self.assertEqual(p.writes, [])

    def test_cross_origin_confirmation_blocked_before_put(self):
        p = self.platforms
        p.confirmation = "https://api.cnb.cool.example/" + PATH + "/asset-upload-confirmation/key/file"
        with self.assertRaisesRegex(mirror.ReleaseError, "confirmation URL"):
            self.run_sync("publish")
        self.assertEqual(p.uploaded, {})
        self.assertTrue(p.release["draft"])

    def test_public_bytes_checked_even_for_existing_release(self):
        p = self.platforms
        self.run_sync("publish")
        p.writes.clear()
        p.replacement = b"not a release"
        with self.assertRaisesRegex(mirror.ReleaseError, "differs"):
            self.run_sync("publish")
        self.assertEqual(p.writes, [])

    def test_only_retry_reads_while_waiting(self):
        with patch.object(mirror.time, "sleep") as sleep:
            read = unittest.mock.Mock(side_effect=[mirror.NotReady("404"), "ready"])
            self.assertEqual(mirror.wait_for(read, 60), "ready")
            sleep.assert_called_once()
            read = unittest.mock.Mock(side_effect=mirror.ReleaseError("hash conflict"))
            with self.assertRaises(mirror.ReleaseError):
                mirror.wait_for(read, 60)
            read.assert_called_once()


class TransportTests(unittest.TestCase):
    def test_redirect_blocked_without_printing_secret(self):
        url = "https://api.cnb.cool/api/secret"
        with patch.object(mirror.urllib.request, "build_opener") as opener:
            send = opener.return_value.open
            send.side_effect = urllib.error.HTTPError(url, 302, "redirect", {"Location": "https://example.org/"}, None)
            with self.assertRaises(mirror.ReleaseError) as error:
                mirror.request(url, method="POST", data=b"", headers={"Authorization": "Bearer secret"})
            send.assert_called_once()
            self.assertNotIn("secret", str(error.exception))

    def test_download_and_upload_reject_untrusted_domains(self):
        for url in ("http://asset.cnb.cool/a", "https://asset.cnb.cool.example/a", "https://a@asset.cnb.cool/a",
                    "https://asset.cnb.cool:1234/a"):
            with self.subTest(url=url), self.assertRaises(mirror.ReleaseError):
                mirror.trusted_url(url, ("asset.cnb.cool",))


@unittest.skipUnless(os.name == "posix" and shutil.which("git") and shutil.which("bash"),
                     "Ref tests run on the Linux CI host with Git and Bash")
class RefTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        # The only allowed Git transport is a private directory in this test.
        self.env = dict(PATH=os.environ["PATH"], HOME=tmp.name, GIT_CONFIG_NOSYSTEM="1",
                        GIT_ALLOW_PROTOCOL="file", CNB_REPO=REPO, RELEASE_TAG=TAG)
        self.git("init", "-q", "-b", "main")
        self.git("config", "user.name", "Offline test")
        self.git("config", "user.email", "test@example.invalid")
        self.remote = str(self.root / "remote.git")
        self.git("init", "-q", "--bare", "-b", "main", self.remote)
        self.git("config", f"url.{self.remote}.insteadOf", f"https://cnb.cool/{REPO}.git")
        self.git("commit", "--allow-empty", "-qm", "initial")
        self.git("tag", "-a", TAG, "-m", TAG)
        self.env["RELEASE_COMMIT"] = self.git("rev-parse", "HEAD")

    def git(self, *args):
        return subprocess.check_output(["git", *args], env=self.env, cwd=self.root, text=True).strip()

    def sync(self, *, token=True, success=True):
        script = Path(mirror.__file__).with_name("sync_cnb_refs.sh")
        env = dict(self.env, CNB_TOKEN="fake" if token else "")
        result = subprocess.run(["bash", str(script)], cwd=self.root, env=env, capture_output=True, text=True)
        self.assertEqual(result.returncode == 0, success, result.stderr + result.stdout)

    def test_missing_token_and_tag_then_optional_push_and_repeat(self):
        self.sync(token=False, success=False)
        self.assertEqual(self.git("ls-remote", self.remote), "")
        self.sync()
        self.assertEqual(self.git("ls-remote", self.remote, "refs/tags/" + TAG).split()[0],
                         self.git("rev-parse", "refs/tags/" + TAG))
        self.sync(token=False)
        self.git("commit", "--allow-empty", "-qm", "new main")
        self.git("push", "-q", self.remote, "main")
        self.sync()
        self.assertEqual(self.git("ls-remote", self.remote, "refs/heads/main").split()[0],
                         self.git("rev-parse", "HEAD"))

    def test_tag_conflict_does_not_move_main(self):
        self.git("push", "-q", self.remote, "HEAD:refs/tags/" + TAG)
        before = self.git("ls-remote", self.remote)
        self.sync(success=False)
        self.assertEqual(before, self.git("ls-remote", self.remote))

    def test_divergent_history_does_not_push_a_tag(self):
        self.git("switch", "--orphan", "other")
        self.git("commit", "--allow-empty", "-qm", "unrelated")
        self.git("push", "-q", self.remote, "HEAD:refs/heads/main")
        before = self.git("ls-remote", self.remote)
        self.sync(success=False)
        self.assertEqual(before, self.git("ls-remote", self.remote))


if __name__ == "__main__":
    unittest.main()
