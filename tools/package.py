"""Create the local, offline BoardTrace 1.0.0 distribution from a validated build.
Usage after the tests in BUILD.md: python -I -B -X utf8 tools/package.py
"""
from pathlib import Path
from zipfile import ZipFile,ZIP_DEFLATED
from html.parser import HTMLParser
from datetime import datetime
import json, hashlib, re, io, sys
p=Path(__file__).resolve().parents[1]
out=p/'dist';out.mkdir(exist_ok=True)
assert not sys.flags.optimize and p==Path.cwd().resolve()
version='1.0.0'; runname='BoardTrace-'+version+'-Windows';srcname='BoardTrace-'+version+'-Source'
dest=out/runname
def h(b):return hashlib.sha256(b).hexdigest()
def blob(name):
    f=p/name
    assert f.is_file() and f.resolve().is_relative_to(p) and not f.is_symlink()
    return f.read_bytes()
def obj(name):return json.loads(blob(name).decode('utf-8-sig'))
def latest(folder,pat):return max((p/folder).glob(pat),key=lambda x:x.stat().st_mtime_ns)
def line(name,reg):return int(re.search(reg,blob(name).decode('utf-8-sig')).group(1))
def utf(data):return data.replace('\r\n','\n').replace('\n','\r\n').encode('utf-8-sig')
def fileset(entries):
    assert all('/../' not in '/'+x+'/' and '\\' not in x and not x.startswith('/') and ':' not in x for x in entries)
    assert len({x.casefold() for x in entries})==len(entries)
    return {k:h(v) for k,v in sorted(entries.items())}
def withmanifest(entries):
    checks=fileset(entries)
    entries['SHA256SUMS.txt']=''.join(f'{value}  {name}\r\n' for name,value in checks.items()).encode('utf-8')
def archive(folder,entries):
    zfile=out/(folder+'.zip')
    with ZipFile(zfile,'x',compression=ZIP_DEFLATED,compresslevel=9) as z:
        for path,data in sorted(entries.items()):z.writestr(folder+'/'+path,data)
    with ZipFile(zfile) as z:
        assert not z.testzip()
        assert len(z.infolist())==len(entries)
        assert all(z.read(folder+'/'+k)==v for k,v in entries.items())
    return h(zfile.read_bytes())
qa={
 'import':'qa/import/checks.txt','import_reference':'qa/import/reference.txt',
 'store':'qa/store/latest.txt','sqlite':'qa/store/sqlite-readback.json',
 'analysis':latest('qa/analysis','result-*.json'),'integration':latest('qa/integration','check-*.json'),
 'visual':latest('qa/visual','*/result.json'),'cross':latest('qa/analysis','cross-*.json'),
 'load':latest('qa/audit','package-*.json')}
exe=blob('build/BoardTrace.exe');digest=h(exe)
a,c,v,i,q,j=[obj(qa[k]) for k in ('analysis','cross','visual','integration','load','sqlite')]
assert a['pass'] and c['pass'] and c['library']=='BoardTrace.exe' and c['librarySha256']==digest and q['exe']==digest
assert v['alerts']==[] and q['rows']==100000 and q['final']==36000 and q['first']==20000 and q['boards']==40000 and q['retests']==20000
assert 'PASS Python vs .NET.' in blob(qa['import_reference']).decode('utf-8-sig')
assert j['result']=='PASS' and len(j['checks'])==5 and j['run'] in blob(qa['store']).decode('utf-8-sig')
checkcounts={'导入':line(qa['import'],r'PASS all (\d+) assertions'),'存储与工单':line(qa['store'],r'RESULT PASS (\d+) assertions'),
'追溯与统计':a['checks'],'跨模块业务':i['passed'],'界面操作':v['passed'],'独立交叉':c['checks'],'交付程序集':q['passed']}
assert all(x>0 for x in checkcounts.values()) and v['images']>=31
pictures={'overview':'01-overview','preview':'03-preview','trace':'06-sn','repair':'10-proof','yield':'14-yield'}
for name,original in pictures.items():
    rendered=blob(qa['visual'].parent/(original+'.png'))
    assert rendered.startswith(bytes.fromhex('89504e470d0a1a0a'))
demo=obj('tests/sample-oracle.json')
assert demo['total']==[418,363,404,41] and demo['after']==[418,363,405,42] and demo['rows']==1298
assert all(h(blob('examples/'+name))==value for name,value in c['examples'].items())
summary={
 'product':'BoardTrace','version':version,'built_for':'Windows .NET Framework 4.8 + WinSQLite',
 'exe_sha256':digest,'synthetic':True,'assertions_by_suite':checkcounts,'samples':demo,
 'ui_offscreen':{'images':v['images'],'clipping_alerts':v['alerts']},'stress_run':q,
 'independent_sqlite_check':{'version':j['sqlite'],'fixtures':len(j['checks'])},
 'limitations':['无真实产线数据','没有控制物理设备','离屏界面测试未操作人工桌面','未覆盖全系列 Windows 镜像','没有真实突然断电试验']}
parts=[f'  {key}   {num:,} 项通过' for key,num in checkcounts.items()]
t=q['timing']
report=f'''BoardTrace {version} 本地验收记录

执行文件 SHA-256
{digest}

环境与方法
Windows 本机编译，使用系统自带 WinSQLite。样本全部由本地脚本生成。以下各层含重复覆盖和逐行断言，不相加作为独立业务场景数。

{chr(10).join(parts)}

演示与复测
  1,298 条事件，420 个板号，426 条烧录记录，872 条测试记录。
  418 块受测，363 块首次通过，404 块最终通过。仅烧录的 2 块不计入分母。
  BT26-0417 补录复测后，首过不变，最终通过 405 块，复测板数从 41 增至 42。
  预检混合样本识别 1 条新增、1 条重复、1 条冲突和 2 条异常。
  先导入两张 Excel 工作表，再补完整 CSV，识别 36 条重复，最终保留 1,298 条事件。

大批量验证
  单次导入 {q['rows']:,} 条事件，{q['boards']:,} 个不同板号。刻意将部分次日复测放在首测之前。
  重新开库后按首测日筛选，直通率 50%，最终良率 90%，2 万块有复测。
  导出全部事件再导回后，10 万条全部判为重复，新增为零。
  本次耗时为读取预检 {t['parse_and_preview_ms']} ms，事务提交 {t['transaction_ms']} ms，重新开库与读取 {t['reopen_read_ms']} ms，分析 {t['analytics_ms']} ms，导出 {t['csv_export_ms']} ms，回导预检 {t['reimport_preview_ms']} ms。
  这些是独立进程调用交付 EXE 中实际方法的单次测量，不含人工选文件或完整表格绘制时间。测试进程峰值工作集约 {q['peakProcessMiB']} MiB，含独立测试程序和多个结果集合。

复核与修复
  Python 独立生成四份各 4,096 行的 CSV、TSV、XLSX，核对全部 11 个字段及实际来源行。
  另一 SQLite 引擎只读复核 5 个合成资料库，包含 10,000 条来源明细、备份、工单历史和事务回滚。
  已验证磁盘写满模拟、并发变动、旧复测记录、同刻复测、错误板号和工位、相似板号跳转、错误库用途等反例。
  空首表可改选后续工作表。修改源文件会拦截旧预览。特殊前缀板号在事件 CSV 导出回导中保持原值。
  在 4 种尺寸下生成 {v['images']} 张离屏结果图，自动核对可见按钮水平边界，抽查图面。交付 EXE 直接加载全部 7 个页面。

未核实范围
  未接入真实产线、实际工位或客户资料。未用系统键鼠验证文件选择框、真实扫码设备，未实测不同 Windows 版本、物理断电或多机并发。
  当前版本适合本地单机核验。真实交付前需用工厂实际字段、时钟、工位规则和独立总量核对。
'''
examples=['examples/生产记录.csv','examples/空白模板.csv','examples/复测补录.csv','examples/重复与异常.csv','examples/分站样表.xlsx']
docs=['docs/'+x for x in ('Import.md','Store.md','Analysis.md','使用指南.txt')]+['docs/'+k+'.png' for k in pictures]
runtime={k:blob(k) for k in examples+docs+['README.md','README.en.md','LICENSE','docs/Validation.md']}
for name,original in pictures.items():
    runtime['docs/'+name+'.png']=blob(qa['visual'].parent/(original+'.png'))
runtime.update({'BoardTrace.exe':exe,'先读我.txt':utf(blob('docs/先读我.txt').decode('utf-8-sig')),
'快速上手.html':blob('docs/快速上手.html').replace(b'src="',b'src="docs/'),
'验证报告.txt':utf(report),'docs/validation.json':(json.dumps(summary,ensure_ascii=False,indent=2)+'\n').encode()})
class ValidateHTML(HTMLParser):
    def __init__(self):super().__init__();self.images=[];self.anchors=set();self.refs=[]
    def handle_starttag(self,tag,attrs):
        a=dict(attrs)
        assert tag not in ('script','iframe','object','link')
        if 'id'in a:self.anchors.add(a['id'])
        if tag=='img':self.images.append(a['src'])
        if tag=='a':self.refs.append(a['href'])
html=ValidateHTML();html.feed(runtime['快速上手.html'].decode())
assert len(html.images)==5 and all(name in runtime for name in html.images)
assert all(x.startswith('#') and x[1:] in html.anchors for x in html.refs)
assert all(not k.endswith(('.db','.sqlite','.pfx','.pem','.key','.log')) for k in runtime)
withmanifest(runtime)
source={k:blob(k) for k in ['README.md','README.en.md','LICENSE','.gitignore','.gitattributes','docs/Validation.md','docs/validation.json','BUILD.md','build.ps1','tools/Brand.cs','tools/generate_samples.py','tools/package.py','docs/先读我.txt','docs/快速上手.html']+examples+docs}
for name,allowed in [('src',{'.cs','.manifest','.xaml'}),('tests',{'.cs','.py','.json','.ps1'})]:
    for f in (p/name).rglob('*'):
        if not f.is_file():continue
        assert f.suffix in allowed
        path=f.relative_to(p).as_posix();source[path]=blob(path)
for k,vv in source.items():
    if k.endswith(('.png','.xlsx')):continue
    text=vv.decode('utf-8-sig')
    assert not re.search(r'(?im)C:\\Users\\|D:\\AI集团\\|[A-Z_]{4,}_TOKEN\s*=\s*["\x27]\w{8,}|-----BEGIN [A-Z ]*PRIVATE KEY',text),k
withmanifest(source)
for directory in [dest]:
    directory.mkdir(exist_ok=False)
    for filename,data in runtime.items():
        fn=directory/filename;fn.parent.mkdir(exist_ok=True,parents=True)
        with fn.open('xb') as f:f.write(data)
result={runname+'.zip':archive(runname,runtime),srcname+'.zip':archive(srcname,source)}
with (out/'SHA256SUMS.txt').open('xb') as f:
    f.write(''.join(f'{digest}  {name}\r\n' for name,digest in result.items()).encode('utf-8'))
local={'version':version,'verified_at':datetime.now().astimezone().isoformat(timespec='seconds'),'tests':checkcounts,
       'evidence':{k:(p/path).relative_to(p).as_posix() for k,path in qa.items()},'sha256':result,'app':digest,
       'files':{runname:len(runtime),srcname:len(source)},'synthetic_only':True}
(p/'qa'/'package.json').write_text(json.dumps(local,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps(local,ensure_ascii=False,indent=2))
