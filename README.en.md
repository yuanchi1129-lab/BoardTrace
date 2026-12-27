# BoardTrace · Offline PCB production traceability

[Download Windows 1.0.0](https://github.com/yuanchi1129-lab/BoardTrace/releases/download/v1.0.0/BoardTrace-1.0.0-Windows.zip) · [SHA-256](https://github.com/yuanchi1129-lab/BoardTrace/releases/download/v1.0.0/SHA256SUMS.txt) · [中文](README.md) · [MIT](LICENSE)

Trace one board from a firmware flash through functional tests, rework and a verified retest. BoardTrace is a Windows desktop app with a Simplified Chinese interface. It reads English and Chinese column headings, stores data in local SQLite files and works offline without Excel or a database server.

![Yield and test failure dashboard](docs/overview.png)

## Try the sample

Extract the entire portable ZIP into a writable local directory and run `BoardTrace.exe`. Requires Windows 10 or 11, .NET Framework 4.8 and the Windows WinSQLite component. The executable is unsigned.

1. In the sample database (演示库), press **Ctrl+F** and search for `BT26-0417`. The board passed ICT, failed FCT-01, then went through rework.
2. Press **Ctrl+O**, select [the supplied retest](examples/复测补录.csv), review the one new event and confirm. Importing it again produces a duplicate warning.
3. Open 返修管理 → 待复核, find `RW-0003`, and review the passing retest before closing the ticket. Importing the new result changes the final pass count from 404 to 405. The original first-pass count stays at 363 out of 418 tested serial numbers.
4. Select 切换到正式库 in the lower left before importing your own records. Demo and production data stay in separate databases.

## Data model

Use one event per row. Import CSV, TSV, delimited TXT, or an XLSX worksheet. Use text for identifiers. The event key is the case-sensitive serial number, process, station and local timestamp at millisecond precision. Duplicate events are skipped and conflicting versions are held for review. Save the preview report before leaving it.

```csv
SN,Product,Batch,Kind,At,Station,Result,Firmware,Defect,Operator,Note
000091,A7,B01,FLASH,2026-12-14 08:30:05.120,FL01,PASS,v1.8.3,,E01,
000091,A7,B01,TEST,2026-12-14 08:32:00,FCT-02,FAIL,v1.8.3,Connector,E02,First test
000091,A7,B01,TEST,2026-12-14 09:12:05,FCT-02,PASS,v1.8.3,,E03,Retest
```

Limits per input file or worksheet are 32 MiB per file, 100,000 data rows per sheet, 256 columns and 2 million cells. Convert formulas to values first. Hidden rows are included.

Only tested serial numbers enter the yield denominator. For each serial number, the first result at every recorded test station must pass for first-pass yield. Final yield uses the latest result per station. A date filter selects boards by their first qualifying test and includes subsequent retests, even on later days. The software cannot infer a missing mandatory station without a process route. It neither controls equipment nor authorizes shipment.

## Storage and build

The app stores `demo.db` and `production.db` in `BoardTrace-data` next to the executable. Use 数据管理 → 备份数据库 to make an independent backup outside that folder. Databases and exports are unencrypted. Keep production data and backups out of Git.

To build from the repository root on Windows with PowerShell 7.2+ and .NET SDK 8+:

```powershell
pwsh -NoProfile -File .\build.ps1 -Part App
.\build\BoardTrace.exe
```

See the [build and test commands](https://github.com/yuanchi1129-lab/BoardTrace/blob/v1.0.0/BUILD.md). Verification used synthetic records and offscreen views. Validate the column mapping and yield rules with a controlled sample before use on a real line. Use synthetic examples in issue reports.

Developed and tested with AI assistance. Released under the [MIT License](LICENSE).
