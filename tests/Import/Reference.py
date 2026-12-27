"""Independent parser cross-check. Build Import first, then python -I -B -X utf8 tests/Import/Reference.py."""
import csv
import hashlib
import io
import os
from datetime import datetime, timedelta
from pathlib import Path
import subprocess
from xml.sax.saxutils import escape
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parents[2]
TMP = ROOT / "tmp" / "import" / "reference"
QA = ROOT / "qa" / "import"
COUNT = 4096
HEADER = ["Serial Number", "产品", "Lot No", "工序", "时间", "Station ID", "Verdict", "FW Version",
          "Failure Reason", "Operator ID", "Notes"]
CELLS = "ABCDEFGHIJK"
XML = "http://schemas.openxmlformats.org/spreadsheetml/2006/main"
REL = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
BASE = datetime(2026, 12, 20, 23, 49, 50, 123000)
EPOCH = datetime(1899, 12, 30)


def rows():
    for i in range(COUNT):
        stamp = BASE + timedelta(milliseconds=i * 216947)
        sn = "21E004" if i == 0 else ("0" + str(i).zfill(20) if i % 2 else f"e-X-{i:04}")
        flash = i % 5 == 0
        good = i % 13 != 0
        note = ["同板多工序", "测试,重写", '引号"与\t制表', "a & b < c", "a\nb", "℃ 工位 β", "'001", "", "半角;冒号"][i % 9]
        row = [sn, "控制器甲", "0007", "FLASH" if flash else "TEST", stamp.isoformat(" ", "milliseconds"),
               "F1" if flash else "A4", "PASS" if good else "FAIL", "v1.08", "" if good else "ERR2", "0002", note]
        yield stamp, row


def add_record(digest, row, source):
    digest.update(("\x1f".join(row + [str(source)]) + "\n").encode("utf-8"))


def delimited(path, sep, encoding):
    digest = hashlib.sha256()
    buf = io.StringIO(newline="")
    writer = csv.writer(buf, delimiter=sep, lineterminator="\r\n", quoting=csv.QUOTE_ALL)
    writer.writerow(HEADER)
    source = 2
    for _, row in rows():
        add_record(digest, row, source)
        source += 1 + row[-1].count("\n")
        writer.writerow(row)
    path.write_bytes(buf.getvalue().encode(encoding))
    return digest.hexdigest()


def workbook(path):
    digest = hashlib.sha256()
    sheet = [f'<worksheet xmlns="{XML}"><sheetData>']

    def emit(source, row, stamp=None):
        sheet.append(f'<row r="{source}">')
        for col, cell in zip(CELLS, row):
            if not cell:
                continue
            if col == "E" and stamp is not None:
                value = (stamp - EPOCH).total_seconds()/86400
                sheet.append(f'<c r="{col}{source}" s="1"><v>{value:.12f}</v></c>')
            else:
                sheet.append(f'<c r="{col}{source}" t="inlineStr"><is><t>{escape(cell)}</t></is></c>')
        sheet.append("</row>")

    emit(1, HEADER)
    for i, (stamp, row) in enumerate(rows()):
        source = 2 + i * 2
        add_record(digest, row, source)
        emit(source, row, stamp)
    sheet.append("</sheetData></worksheet>")
    with ZipFile(path, "w", compression=ZIP_DEFLATED) as book:
        book.writestr("[Content_Types].xml", (
            '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'
            '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
            '<Default Extension="xml" ContentType="application/xml"/>'
            f'<Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>'
            '<Override PartName="/xl/worksheets/tab.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>'
            '<Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>'))
        book.writestr("_rels/.rels", (
            '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
            f'<Relationship Id="r0" Type="{REL}/officeDocument" Target="xl/workbook.xml"/></Relationships>'))
        book.writestr("xl/workbook.xml", (
            f'<workbook xmlns="{XML}" xmlns:r="{REL}"><sheets><sheet name="工序" sheetId="1" r:id="r1"/></sheets></workbook>'))
        book.writestr("xl/_rels/workbook.xml.rels", (
            '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
            f'<Relationship Id="r1" Type="{REL}/worksheet" Target="worksheets/tab.xml"/>'
            f'<Relationship Id="r2" Type="{REL}/styles" Target="styles.xml"/></Relationships>'))
        book.writestr("xl/styles.xml", (
            f'<styleSheet xmlns="{XML}"><cellXfs count="2"><xf numFmtId="0"/><xf numFmtId="22"/></cellXfs></styleSheet>'))
        book.writestr("xl/worksheets/tab.xml", "".join(sheet))
    return digest.hexdigest()


PS = r"""
$ErrorActionPreference = "Stop"
[void][System.Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath "tmp\import\Import.exe").ProviderPath)
foreach($name in @("utf8.csv","gb18030.csv","utf16.tsv","excel.xlsx")){
    $table=[BoardTrace.Intake]::Read((Resolve-Path -LiteralPath ("tmp\import\reference\"+$name)).ProviderPath,"")
    $rows=[BoardTrace.Intake]::Parse($table,[BoardTrace.Intake]::Suggest($table),"AUTO")
    $buffer=New-Object System.Text.StringBuilder
    foreach($line in $rows){
        if($line.Error.Length -gt 0){throw ("Invalid row "+$line.Row+" "+$line.Error)}
        $r=$line.Record
        $stamp=$r.At.ToString("yyyy-MM-dd HH:mm:ss.fff",[Globalization.CultureInfo]::InvariantCulture)
        $fields=@($r.Sn,$r.Product,$r.Batch,$r.Kind,$stamp,$r.Station,$r.Result,$r.Firmware,$r.Defect,$r.Operator,$r.Note,$r.SourceRow)
        [void]$buffer.Append(($fields -join [char]31)).Append([char]10)
    }
    $hasher=[Security.Cryptography.SHA256]::Create()
    try {$sha=[BitConverter]::ToString($hasher.ComputeHash([Text.Encoding]::UTF8.GetBytes($buffer.ToString()))).Replace("-","").ToLowerInvariant()}
    finally {$hasher.Dispose()}
    $name+" "+$rows.Count+" "+$sha
}
"""


def main():
    if not (ROOT / "tmp" / "import" / "Import.exe").is_file():
        raise SystemExit("Build with build.ps1 -Part Import first.")
    TMP.mkdir(parents=True, exist_ok=True)
    QA.mkdir(parents=True, exist_ok=True)
    reference = {
        "utf8.csv": delimited(TMP / "utf8.csv", ",", "utf-8-sig"),
        "gb18030.csv": delimited(TMP / "gb18030.csv", ";", "gb18030"),
        "utf16.tsv": delimited(TMP / "utf16.tsv", "\t", "utf-16"),
        "excel.xlsx": workbook(TMP / "excel.xlsx"),
    }
    powershell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    result = subprocess.run(
        [str(powershell), "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", PS],
        cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=70,
        env=dict(os.environ, TEMP=str(TMP), TMP=str(TMP), TMPDIR=str(TMP)),
        creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:
        raise RuntimeError("Reference run failed. " + result.stderr.decode("gb18030","replace")[:420])
    lines = result.stdout.decode("ascii").splitlines()
    expected_lines = [f"{name} {COUNT} {digest}" for name, digest in reference.items()]
    if lines != expected_lines:
        raise RuntimeError(f"Mismatch. Expected {expected_lines!r}; got {lines!r}")
    report = "\n".join(["PASS Python vs .NET. Synthetic data only. 11 fields plus physical source row.", *lines, ""])
    (QA / "reference.txt").write_text(report, encoding="utf-8")
    print(report)


if __name__ == "__main__":
    main()
