"""Prepare synthetic WPS documents locally, or bundle the tools for an offline Mac."""

import argparse
import json
import shutil
import sys
import tempfile
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo


ADAPTER = "wps-js/wps-translate-adapter.js"
BRIDGE = "core/src/bridge/host-bridge.js"
SMOKE = "tests/wps-jsapi-smoke.js"
SCRIPT = Path(__file__).resolve()
ARCHIVE = getattr(__loader__, "archive", None)


def source(name):
    if ARCHIVE:
        with ZipFile(ARCHIVE) as package:
            return package.read(name).decode("utf-8")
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
        SMOKE: source(SMOKE),
    }
    with ZipFile(target, "x") as archive:
        for name, text in files.items():
            archive.writestr(ZipInfo(name), text.encode("utf-8"), compress_type=ZIP_DEFLATED)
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
    # Use the unmodified adapter and bridge. Both fetch and window.fetch in
    # the bridge scope refer to the in-memory transport supplied by the test.
    (plugin / "test.js").write_text(
        "var fixtureRoot = " + json.dumps(lab.as_posix()) + ";\n"
        "function loadAdapter(globalThis, window) {\n" + adapter +
        "\nreturn globalThis.WpsTranslateHost;\n}\n"
        "function loadBridge(host, fetch) {\n"
        "var window = { WpsTranslateHost: host, fetch: fetch }, globalThis = window;\n" + bridge +
        "\nreturn window.DocTranslatorBridge.createBridge();\n}\n" + smoke, encoding="utf-8")
    return lab


def main():
    parser = argparse.ArgumentParser(description="准备 WPS 文字离线验收文件。默认只创建临时目录。", allow_abbrev=False)
    parser.add_argument("parent", nargs="?", type=Path, help="新建测试目录的位置，建议使用测试账户的主目录")
    parser.add_argument("--stage", action="store_true", help="仅在独立测试账户中新建 jsaddons。请先退出 WPS")
    if SCRIPT.name != "__main__.py":
        parser.add_argument("--bundle", type=Path, metavar="FILE.zip", help="在仓库中生成可直接用 Python 3 运行的离线包")
    args = parser.parse_args()
    try:
        if getattr(args, "bundle", None):
            if args.parent or args.stage:
                parser.error("--bundle 不能与测试目录或 --stage 同时使用。")
            print(bundle(args.bundle))
            return
        target = test_profile() if args.stage else None
        lab = prepare(args.parent)
        if target:
            # copytree also rejects a directory created after the initial check.
            shutil.copytree(lab / "jsaddons", target)
        print(lab)
    except (OSError, ValueError) as error:
        parser.exit(1, str(error) + "\n")


if __name__ == "__main__":
    main()
