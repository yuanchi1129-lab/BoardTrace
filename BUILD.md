# 本地开发与复测

BoardTrace 1.0.0 使用 C#、WPF、.NET Framework 4.8 和 Windows 系统的 winsqlite3.dll。没有在线包依赖。运行版仅需支持这些组件的 Windows。源码编译需 Windows、PowerShell 7.2 以上和 .NET SDK 8 或更高版本附带的 Roslyn。独立参考测试使用 Python 3.12 标准库。

在解压后的源码根目录执行以下命令。所有测试只在项目的 tmp、build 和 qa 中生成新资料，调用自制合成样本。运行前请确认 dotnet 在 PATH 中。脚本从 %ProgramFiles%\dotnet\sdk\*\Roslyn\bincore\csc.dll 选择本机编译器。PowerShell 请使用 pwsh。

~~~powershell
pwsh -NoProfile -File .\build.ps1 -Part App
pwsh -NoProfile -File .\build.ps1 -Part All
python -I -B -X utf8 .\tests\Import\Reference.py
python -I -B -X utf8 .\tests\Store\audit.py
pwsh -NoProfile -File .\tests\Analysis\Cross\CrossCheck.ps1 -Target App
pwsh -NoProfile -File .\build.ps1 -Part Audit
~~~

- App 生成 build/BoardTrace.exe，嵌入主题、使用指南和只读生产样本。程序本身无需运行安装器。
- All 依次运行导入层、存储层、分析层、程序构建、业务联调与 WPF 离屏控件测试。Visual 不打开生产资料库，不使用系统剪贴板、键鼠或已有窗口。
- Reference.py 分别生成 4,096 条 UTF-8、GB18030、UTF-16 TSV 与 XLSX 数据，独立对照 11 个业务字段和源行号。audit.py 以独立 SQLite 引擎只读核对测试库。
- CrossCheck 用独立入口直接引用应用程序的导入层及存储层。Audit 单独链接与 build/BoardTrace.exe 相同的可执行程序集，读取嵌入资源并测试 7 个视图，另用十万行合成事件复查重开、导出、再导入。Audit 需要可用工作空间和数百 MiB 临时内存。
- 单独运行 -Part Core、Import、Store、Analysis、Integration、Visual 可定位各层。tools/generate_samples.py 在新的源代码副本中可以重建 examples 和 tests/sample-oracle.json，执行时会替换这些合成样本，正式数据应保存在其他位置。

## 代码位置

- src/Model.cs 事件、工单、导入批次与快照模型。
- src/Import 纯数据的文本、工作簿、时间、字段和导出回读规则。
- src/Store WinSQLite 封装、事务、备份、导入冲突与工单状态。
- src/Analysis 单板汇总、工位观察、跨日良率和异常提示。
- src/UI 本机 WPF 界面、资料库切换、预检、导出与报表。
- tests 包含逐层验证、独立参考、回归测试和交付版验收。

## 复用与边界

沿用原有 Windows 工具的本地 Roslyn 直编方式，复用系统自带数据库、XML、压缩、编码和绘图能力。未打包第三方软件、运行时、模型、客户文件、生产数据库或账号配置。可读数据的大小受机器内存和应用上限共同限制。项目按 MIT 许可证发布，详见根目录 LICENSE。

## 制作本地发布包

上面的 All 不包含后续两项 Python 独立检查、CrossCheck 和 Audit。请依次运行完整命令，保留结果。交叉测试最后一次须指定 -Target App。确认 dist 中没有同版交付目录、同名 ZIP 或校验清单。打包使用最近一次通过的离屏测试截图，不要求另一台电脑产生相同的字体像素。

~~~powershell
python -I -B -X utf8 .\tools\package.py
~~~

生成的 Windows 包只有运行所需程序、示例、指南、公开测试摘要和 MIT 许可。源码包还包括维护脚本及测试代码。运行库随 Windows 提供。Python、PowerShell 7 和 .NET SDK 用于开发和测试，不是便携程序的运行依赖。

为了保护本地记录，默认忽略额外的 CSV、TSV、XLSX 和数据库。新增可分享的合成样本时请显式确认文件内容并更新打包清单。重新编译的字节一致性受编译器与系统绘图组件版本影响，请以测试断言和各自发布清单为准。
