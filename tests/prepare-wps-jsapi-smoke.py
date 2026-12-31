"""Prepare two synthetic documents and a standalone WPS add-in. Does not install it."""

import json
import sys
import tempfile
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile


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
    tests = Path(__file__).resolve().parent
    adapter = (tests.parent / "wps-js/wps-translate-adapter.js").read_text(encoding="utf-8")
    smoke = (tests / "wps-jsapi-smoke.js").read_text(encoding="utf-8")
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
    # Load the unchanged adapter in the selected scope, never in the installed product.
    (plugin / "test.js").write_text(
        "var fixtureRoot = " + json.dumps(lab.as_posix()) + ";\n"
        "function loadAdapter(globalThis, window) {\n" + adapter +
        "\nreturn globalThis.WpsTranslateHost;\n}\n" + smoke, encoding="utf-8")
    print(lab)


if __name__ == "__main__":
    prepare(sys.argv[1] if len(sys.argv) > 1 else None)
