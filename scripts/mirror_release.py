"""Copy a published GitHub release to CNB on tag_push, or verify both publicly."""

import argparse
import hashlib
import json
import os
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

GITHUB = "borisxxz/word-wps-doc-translator"
CNB = "boris007/word-wps-doc-translator"
API = "https://api.cnb.cool"
SUMS = "SHA256SUMS.txt"
MAX_BYTES = 32 * 1024 * 1024


class ReleaseError(Exception):
    """Public diagnostic. Never include API bodies, signed URLs or credentials."""


class NotReady(ReleaseError):
    """A read can be retried while the other platform is publishing."""


def require(condition, message):
    if not condition:
        raise ReleaseError(message)


def digest(content):
    return hashlib.sha256(content).hexdigest()


def wait_for(read, seconds):
    deadline = time.monotonic() + seconds
    while True:
        try:
            return read()
        except NotReady as error:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise
            print(f"Waiting for publication ({error})", flush=True)
            time.sleep(min(20, remaining))


class NoRedirect(urllib.request.HTTPRedirectHandler):
    # Only anonymous downloads may follow a redirect. Signed PUTs and the
    # authenticated CNB API must never forward credentials to another origin.
    def redirect_request(self, *args, **kwargs):
        return None


def trusted_url(url, domains):
    parsed = urllib.parse.urlsplit(url)
    require(parsed.scheme == "https" and not parsed.username and not parsed.password
            and parsed.port in (None, 443) and parsed.hostname
            and any(parsed.hostname == d or parsed.hostname.endswith("." + d) for d in domains),
            "Unexpected service or storage URL")


def request(url, *, method="GET", data=None, headers=None, missing_ok=False, redirects=()):
    opener = urllib.request.build_opener(NoRedirect)
    for _ in range(5):
        if redirects:
            require(method == "GET" and not headers and not data, "Only public downloads may redirect")
            trusted_url(url, redirects)
        req = urllib.request.Request(url, data=data, headers=headers or {}, method=method)
        host = urllib.parse.urlsplit(url).hostname
        try:
            with opener.open(req, timeout=45) as response:
                content = response.read(MAX_BYTES + 1)
                require(len(content) <= MAX_BYTES, "Response exceeds release size limit")
                return content
        except urllib.error.HTTPError as error:
            with error:
                if redirects and error.code in (301, 302, 303, 307, 308) and error.headers.get("Location"):
                    url = urllib.parse.urljoin(url, error.headers["Location"])
                    continue
                if missing_ok and error.code == 404:
                    return None
                cls = NotReady if method == "GET" and (error.code in (404, 408, 429) or error.code >= 500) else ReleaseError
                raise cls(f"{host} returned HTTP {error.code} for {method}") from None
        except (OSError, urllib.error.URLError):
            cls = NotReady if method == "GET" else ReleaseError
            raise cls(f"{host} {method} failed, check connectivity") from None
    raise ReleaseError("Too many download redirects")


def github(repo, endpoint):
    headers = {}
    # The GitHub runner has a read-only token. Asset downloads remain anonymous.
    if os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("GH_TOKEN"):
        headers["Authorization"] = "Bearer " + os.environ["GH_TOKEN"]
    return json.loads(request(f"https://api.github.com/repos/{repo}/{endpoint}", headers=headers))


def source_files(repo, tag):
    release = github(repo, f"releases/tags/{tag}")
    require(release["tag_name"] == tag and not release["draft"] and not release["prerelease"],
            "Expected a published GitHub stable release")
    exe = f"WordDocTranslator-Setup-{tag}.exe"
    assets = release["assets"]
    if len(assets) < 2 or any(a["state"] != "uploaded" for a in assets):
        raise NotReady("GitHub attachments not ready")
    require(sorted(a["name"] for a in assets) == [SUMS, exe], "Unexpected GitHub attachment set")
    files = {}
    for asset in assets:
        name = asset["name"]
        expected = f"https://github.com/{repo}/releases/download/{tag}/{name}"
        require(asset["browser_download_url"] == expected, "Unexpected GitHub download URL")
        data = request(expected, redirects=("github.com", "githubusercontent.com"))
        require(0 < len(data) == asset["size"] and asset.get("digest") == "sha256:" + digest(data),
                f"GitHub metadata mismatch for {name}")
        files[name] = data
    # Historical releases use CRLF. Preserve the original bytes in both cases.
    line = f"{digest(files[exe])}  {exe}".encode("ascii")
    require(files[SUMS] in (line + b"\n", line + b"\r\n"), "Invalid SHA256SUMS.txt")
    return {SUMS: files[SUMS], exe: files[exe]}


def verify_public(repo, tag, files):
    for name, original in files.items():
        url = f"https://cnb.cool/{repo}/-/releases/download/{tag}/{name}"
        mirror = request(url, redirects=("cnb.cool", "myqcloud.com"))
        require(mirror == original, f"Public CNB file differs from GitHub: {name}")
        print(f"Verified {name} ({len(original)} bytes, SHA-256 {digest(original)})")


def cnb_api(path, *, method="GET", payload=None, missing_ok=False):
    token = os.environ.get("CNB_TOKEN")
    require(token, "CNB_TOKEN missing from the CNB tag build")
    require(path.startswith("/") and not path.startswith("//"), "Invalid CNB endpoint")
    headers = {"Authorization": f"Bearer {token}", "Accept": "application/vnd.cnb.api+json"}
    data = None
    if payload is not None:
        headers["Content-Type"] = "application/json"
        data = json.dumps(payload, ensure_ascii=False).encode("utf-8")
    elif method == "POST":
        data = b""
    raw = request(API + path, method=method, headers=headers, data=data, missing_ok=missing_ok)
    return json.loads(raw) if raw else None


def upload(path, name, data):
    ticket = cnb_api(path + "/asset-upload-url", method="POST", payload={
        "asset_name": name, "size": len(data), "overwrite": False, "ttl": 0,
    })
    trusted_url(ticket["upload_url"], ("asset.cnb.cool", "myqcloud.com"))
    # The confirmation includes a one-use credential. It must belong to this
    # exact release on the CNB API, even if the service returns an absolute URL.
    verify = urllib.parse.urlsplit(urllib.parse.urljoin(API, ticket["verify_url"]))
    require(verify.scheme == "https" and verify.netloc == "api.cnb.cool"
            and verify.path.startswith(path + "/asset-upload-confirmation/") and not verify.fragment,
            "Unexpected CNB confirmation URL")
    query = urllib.parse.parse_qs(verify.query, keep_blank_values=True)
    query["ttl"] = ["0"]
    request(ticket["upload_url"], method="PUT", data=data, headers={"Content-Type": "application/octet-stream"})
    cnb_api(verify.path + "?" + urllib.parse.urlencode(query, doseq=True), method="POST")
    print(f"Confirmed CNB upload: {name}")


def checked_assets(release, tag, files):
    require(release["tag_name"] == tag and release["tag_commitish"] == "refs/tags/" + tag
            and not release["prerelease"], "CNB release or tag conflict")
    seen = set()
    for asset in release.get("assets") or ():
        name = asset["name"]
        require(name in files and name not in seen, "Unexpected or duplicate CNB attachment")
        require(asset["size"] == len(files[name]) and asset["hash_algo"].lower() == "sha256"
                and asset["hash_value"].lower() == digest(files[name]) and not asset.get("expired_at"),
                f"Existing CNB attachment differs or expires: {name}. No replacement allowed.")
        seen.add(name)
    return seen


def existing_release(base, tag):
    release = cnb_api(f"{base}/tags/{tag}", missing_ok=True)
    if release is not None:
        return release
    # A draft may only be visible in the authenticated list.
    rows = cnb_api(base + "?page=1&page_size=100")
    matches = [r for r in rows if r["tag_name"] == tag]
    require(len(matches) <= 1, "Ambiguous CNB release")
    return matches[0] if matches else None


def publish(source, repo, tag, commit, files):
    tag_info = cnb_api(f"/{repo}/-/git/tags/{tag}")
    ref = github(source, "git/ref/tags/" + tag)
    require(tag_info["name"] == tag and tag_info["commit"]["sha"] == commit
            and tag_info["target"] == ref["object"]["sha"], "GitHub and CNB tag objects differ")

    base = f"/{repo}/-/releases"
    name = f"{tag} - Doc Translator for Word & WPS (Windows x64)"
    exe = f"WordDocTranslator-Setup-{tag}.exe"
    marker = f"[源提交 {commit[:8]}](https://github.com/{source}/commit/{commit})"
    notes = (
        "仅支持 64 位 Windows 上的 64 位 Word 或 WPS 文字。不支持 32 位 Windows、Word 或 WPS。\n\n"
        f"下载 `{exe}` 和 `{SUMS}`，安装前请核对安装包的 SHA-256。\n\n"
        f"`{digest(files[exe])}`\n\n"
        f"[版本说明](https://github.com/{source}/blob/{tag}/docs/release-notes.md) ｜ "
        f"[问题排查](https://cnb.cool/{repo}/-/blob/main/docs/troubleshooting.md) ｜ "
        f"[反馈问题](https://cnb.cool/{repo}/-/issues)\n\n{marker}"
    )
    release = existing_release(base, tag)
    if release is None:
        release = cnb_api(base, method="POST", payload={
            "tag_name": tag, "target_commitish": commit, "name": name, "body": notes,
            "draft": True, "prerelease": False, "make_latest": "false",
        })
        require(release["draft"], "New CNB release is not a draft")
    release_id = str(release["id"])
    require(release_id.isdecimal(), "Invalid release identifier")
    path = base + "/" + release_id
    release = cnb_api(path)
    if release["draft"]:
        require(marker in release["body"] and release["name"] == name, "Refusing to publish an unrelated draft")
    present = checked_assets(release, tag, files)
    for filename, data in files.items():
        if filename not in present:
            upload(path, filename, data)
    ready = cnb_api(path)
    require(checked_assets(ready, tag, files) == set(files), "Incomplete CNB release")
    if ready["draft"]:
        require(release["draft"] and ready["body"] == release["body"] and ready["name"] == name,
                "CNB draft changed during upload")
        latest = github(source, "releases/latest")["tag_name"] == tag
        cnb_api(path, method="PATCH", payload={
            "draft": False, "prerelease": False, "make_latest": "true" if latest else "false",
        })
        ready = cnb_api(path)
    require(not ready["draft"] and checked_assets(ready, tag, files) == set(files),
            "CNB release did not become public")
    print(f"CNB release ready at https://cnb.cool/{repo}/-/releases/tag/{tag}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=("verify", "publish"))
    parser.add_argument("--tag")
    parser.add_argument("--commit")
    parser.add_argument("--source", default=GITHUB, help="GitHub owner/repository")
    parser.add_argument("--repo", default=os.getenv("CNB_REPO_SLUG", CNB), help="CNB group/repository")
    parser.add_argument("--wait", type=int, default=0, help="Seconds to wait per platform")
    args = parser.parse_args()
    if args.mode == "publish":
        args.tag = args.tag or os.getenv("CNB_BRANCH")
        args.commit = args.commit or os.getenv("CNB_COMMIT")
    tag = args.tag or ""
    require(re.fullmatch(r"v[0-9]+\.[0-9]+\.[0-9]+", tag), "Expected a stable vX.Y.Z tag")
    for slug in (args.source, args.repo):
        require(re.fullmatch(r"[A-Za-z0-9_-][A-Za-z0-9_.-]*(/[A-Za-z0-9_-][A-Za-z0-9_.-]*)+", slug),
                "Invalid repository path")
    require(0 <= args.wait <= 1800, "Invalid wait interval")
    if args.mode == "publish":
        require(os.getenv("CNB_EVENT") == "tag_push" and args.commit and os.environ.get("CNB_TOKEN")
                and args.repo == os.getenv("CNB_REPO_SLUG")
                and tag == os.getenv("CNB_BRANCH") and args.commit == os.getenv("CNB_COMMIT"),
                "Publishing requires the original CNB tag build context")
    if args.commit:
        require(re.fullmatch("[0-9a-f]{40}", args.commit), "Invalid commit SHA")
        target = wait_for(lambda: github(args.source, "commits/refs/tags/" + tag), args.wait)
        require(target["sha"] == args.commit, "GitHub tag does not resolve to the expected commit")
    files = wait_for(lambda: source_files(args.source, tag), args.wait)
    if args.mode == "publish":
        publish(args.source, args.repo, tag, args.commit, files)
    wait_for(lambda: verify_public(args.repo, tag, files), args.wait)


if __name__ == "__main__":
    try:
        main()
    except ReleaseError as error:
        sys.exit(str(error))
    except (KeyError, TypeError, AttributeError, ValueError):
        sys.exit("Unexpected API response or URL. Check the release metadata.")
