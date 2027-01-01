"""Prepare synthetic WPS documents locally, or bundle the tools for an offline Mac."""

import argparse
import json
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from zipfile import BadZipFile, ZIP_DEFLATED, ZipFile, ZipInfo


ADAPTER = "wps-js/wps-translate-adapter.js"
BRIDGE = "core/src/bridge/host-bridge.js"
SMOKE = "tests/wps-jsapi-smoke.js"
MOCK = "tests/wps-jsapi-host.cjs"
# Keep the same load order as the WPS task pane. No framework or downloaded
# dependencies are required on the target machine.
QUEUE = (
    "core/src/engine/crypto-sign.js",
    "core/src/engine/smart-skip.js",
    "core/src/engine/inline-tags.js",
    "core/src/engine/glossary.js",
    "core/src/engine/chunker.js",
    "core/src/providers/providers.js",
    "core/src/engine/translator-queue.js",
)
SCRIPT = Path(__file__).resolve()
ARCHIVE = getattr(__loader__, "archive", None)


def source(name):
    if ARCHIVE:
        with ZipFile(ARCHIVE) as package:
            try:
                return package.read(name).decode("utf-8")
            except KeyError:
                raise ValueError(f"验收包缺少文件 {name}，请核对 ZIP。") from None
    # Support both the checkout and an unpacked copy of the portable kit.
    root = SCRIPT.parent if SCRIPT.name == "__main__.py" else SCRIPT.parents[1]
    return (root / name).read_text(encoding="utf-8")


def bundle(target):
    # Generate the fixture paths on the destination machine, never on the builder.
    files = {
        "__main__.py": SCRIPT.read_text(encoding="utf-8"),
        "README.md": source("docs/wps-jsapi-smoke.md"),
        ADAPTER: source(ADAPTER),
        BRIDGE: source(BRIDGE),
        **{name: source(name) for name in QUEUE},
        SMOKE: source(SMOKE),
        MOCK: source(MOCK),
    }
    with ZipFile(target, "x") as archive:
        for name, text in files.items():
            # Keep the archive metadata independent of the build machine.
            entry = ZipInfo(name)
            entry.create_system = 3
            entry.external_attr = 0o100644 << 16
            archive.writestr(entry, text.encode("utf-8"), compress_type=ZIP_DEFLATED)
    return target.resolve()


def test_profile():
    if sys.platform == "darwin":
        base = "Library/Containers/com.kingsoft.wpsoffice.mac/Data/.kingsoft/wps"
    elif sys.platform == "linux":
        base = ".local/share/Kingsoft/wps"
    else:
        raise ValueError("--stage 仅适用于 macOS 或 Linux 的独立 WPS 测试账户。")
    home = Path.home().resolve()
    addons = home / base / "jsaddons"
    if addons.parent.resolve() != addons.parent:
        raise ValueError("插件目录经过链接，请使用独立的本地测试账户。")
    if addons.exists() or addons.is_symlink():
        raise ValueError("已有 jsaddons，未做改动。请使用空白测试账户并保留原插件。")
    return addons


def fixture(folder, side):
    folder.mkdir()
    with ZipFile(folder / "fixture.docx", "x", ZIP_DEFLATED) as doc:
        doc.writestr("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
<Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
</Types>""")
        doc.writestr("_rels/.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
</Relationships>""")
        doc.writestr("word/document.xml", f"""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
<w:body><w:p><w:r><w:t>Heading {side}</w:t></w:r></w:p>
<w:tbl><w:tblPr/><w:tblGrid><w:gridCol w:w="3600"/><w:gridCol w:w="3600"/></w:tblGrid>
<w:tr><w:tc><w:p><w:r><w:t>Left {side}</w:t></w:r></w:p></w:tc>
<w:tc><w:p><w:r><w:t>Right {side}</w:t></w:r></w:p></w:tc></w:tr>
</w:tbl><w:p/></w:body></w:document>""")


def prepare(parent):
    adapter = source(ADAPTER)
    bridge = source(BRIDGE)
    engine = "\n".join(source(name) for name in QUEUE)
    smoke = source(SMOKE)
    lab = Path(tempfile.mkdtemp(prefix="dt-jsapi-", dir=parent)).resolve()
    for side in ("A", "B"):
        fixture(lab / side, side)

    plugin = lab / "jsaddons/DtJsapiSmoke_1.0.0"
    plugin.mkdir(parents=True)
    (plugin.parent / "publish.xml").write_text("""<jsplugins>
  <jsplugin name="DtJsapiSmoke" version="1.0.0" type="wps" url="file://" enable="enable_dev" />
</jsplugins>""", encoding="utf-8")
    (plugin / "ribbon.xml").write_text("""<customUI xmlns="http://schemas.microsoft.com/office/2006/01/customui">
<ribbon><tabs><tab id="DtSmokeTab" label="JSAPI 验收">
<group id="DtSmokeGroup" label="离线测试">
<button id="DtNative" label="核对文档" onAction="TestNative"/>
<button id="DtNoId" label="屏蔽 DocID" onAction="TestWithoutDocID"/>
</group></tab></tabs></ribbon></customUI>""", encoding="utf-8")
    (plugin / "index.html").write_text(
        '<!DOCTYPE html><meta charset="utf-8"><script src="test.js"></script>', encoding="utf-8")
    # Only the bridge gets a transport. Shadow CommonJS globals so hybrid
    # hosts use the bundled browser modules, just like the task pane.
    (plugin / "test.js").write_text(
        "var fixtureRoot = " + json.dumps(lab.as_posix()) + ";\n"
        "function loadAdapter(globalThis, window) {\n" + adapter +
        "\nreturn globalThis.WpsTranslateHost;\n}\n"
        "function loadQueue() {\n"
        "var module, fetch, window = {}, globalThis = window;\n" + engine +
        "\nreturn window.DocTranslatorQueue;\n}\n"
        "function loadBridge(host, fetch) {\n"
        "var module, window = { WpsTranslateHost: host, fetch: fetch }, globalThis = window;\n" + bridge +
        "\nreturn window.DocTranslatorBridge.createBridge();\n}\n" + smoke, encoding="utf-8")
    return lab


def self_test():
    node = shutil.which("node")
    if not node:
        raise ValueError("模拟自检需要 Node.js 22 或更新版本。准备实机验收文件无需 Node.js。")
    with tempfile.TemporaryDirectory(prefix="dt-jsapi-check-") as directory:
        root = Path(directory)
        probe = root / "mock.cjs"
        probe.write_text(source(MOCK), encoding="utf-8")
        plugin = prepare(root) / "jsaddons/DtJsapiSmoke_1.0.0/test.js"
        verified = root / "verified"
        try:
            result = subprocess.run([node, probe, plugin, verified], cwd=root, timeout=60)
        except subprocess.TimeoutExpired:
            raise ValueError("模拟自检超时。") from None
        if result.returncode or not verified.is_file():
            raise ValueError("模拟自检失败，请查看未通过的检查。")
    print("[PASS] JSAPI 模拟自检通过。未启动 WPS，未安装加载项。")


def main():
    parser = argparse.ArgumentParser(description="准备 WPS 文字离线验收文件。默认只创建临时目录。", allow_abbrev=False)
    parser.add_argument("parent", nargs="?", type=Path, help="新建测试目录的位置，建议使用测试账户的主目录")
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument("--self-test", action="store_true", help="用 Node.js 模拟 WPS 并检查生成的插件，无需启动 WPS")
    modes.add_argument("--stage", action="store_true", help="仅在独立测试账户中新建 jsaddons。请先退出 WPS")
    if SCRIPT.name != "__main__.py":
        modes.add_argument("--bundle", type=Path, metavar="FILE.zip", help="在仓库中生成可直接用 Python 3 运行的离线包")
    args = parser.parse_args()
    try:
        if args.self_test:
            if args.parent:
                parser.error("--self-test 自动创建并清理临时目录，无需指定测试目录。")
            self_test()
            return
        if getattr(args, "bundle", None):
            if args.parent:
                parser.error("--bundle 不能与测试目录同时使用。")
            print(bundle(args.bundle))
            return
        target = test_profile() if args.stage else None
        lab = prepare(args.parent)
        if target:
            # copytree also rejects a directory created after the initial check.
            shutil.copytree(lab / "jsaddons", target)
        print(lab)
    except (OSError, ValueError, BadZipFile) as error:
        parser.exit(1, str(error) + "\n")


if __name__ == "__main__":
    main()
