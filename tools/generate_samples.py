"""Offline reproducible fixtures. No real factory input.
Run from BoardTrace with python -I -B -X utf8 tools/generate_samples.py
"""
import csv, random, json, datetime as dt, zipfile, io, collections
from pathlib import Path
from xml.sax.saxutils import escape
p=Path(__file__).resolve().parents[1]
samples=p/'examples'
rng=random.Random(831122)
head=['序列号','产品','批次','类型','时间','工位','结果','固件版本','不良代码','操作员','备注']
def write(name,rows):
    with (samples/name).open('w',encoding='utf-8-sig',newline='') as f:
        out=csv.writer(f);out.writerow(head);out.writerows(rows)
def stamp(t):return t.strftime('%Y-%m-%d %H:%M:%S')
def xlsx(name,sheets):
    # OOXML workbook with inline text cells, keeping leading zeroes.
    ns='http://schemas.openxmlformats.org/spreadsheetml/2006/main'
    nsr='http://schemas.openxmlformats.org/officeDocument/2006/relationships'
    def rels(items):
        return '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'+''.join(f'<Relationship Id="rId{i}" Type="{nsr}/{kind}" Target="{path}"/>' for i,(kind,path) in enumerate(items,1))+'</Relationships>'
    def sheet(rows):
        lines=[]
        for j,row in enumerate([head]+rows,1):
            parts=[f'<c r="{chr(65+i)}{j}" t="inlineStr"><is><t>{escape(val)}</t></is></c>' for i,val in enumerate(row)]
            lines.append(f'<row r="{j}">'+''.join(parts)+'</row>')
        return f'<worksheet xmlns="{ns}"><sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews><cols><col min="1" max="11" width="19" customWidth="1"/><col min="12" max="12" width="24" customWidth="1"/></cols><sheetData>'+''.join(lines)+f'</sheetData><autoFilter ref="A1:K{len(lines)}"/></worksheet>'
    parts={'_rels/.rels':rels([('officeDocument','xl/workbook.xml')])}
    names,links,types=[],[],[]
    for i,(title,rows) in enumerate(sheets,1):
        namepart=f'worksheets/sheet{i}.xml'
        parts['xl/'+namepart]=sheet(rows)
        names.append(f'<sheet name="{title}" sheetId="{i}" r:id="rId{i}"/>')
        links.append(('worksheet',namepart))
        types.append(f'<Override PartName="/xl/{namepart}" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>')
    parts['xl/workbook.xml']=f'<workbook xmlns="{ns}" xmlns:r="{nsr}"><sheets>'+''.join(names)+'</sheets></workbook>'
    parts['xl/_rels/workbook.xml.rels']=rels(links)
    parts['[Content_Types].xml']='<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/> '+''.join(types)+'</Types>'
    with zipfile.ZipFile(samples/name,'w') as z:
        for path,content in parts.items():z.writestr(zipfile.ZipInfo(path,(2026,12,1,0,0,0)),content.encode(),compress_type=zipfile.ZIP_DEFLATED)
rows=[];retest=[];by_sn=collections.defaultdict(list)
for i in range(1,421):
    day=(i-1)//30
    j=(i-1)%30
    sn=f'BT26-{i:04d}'
    t=dt.datetime(2026,12,1,8,10)+dt.timedelta(days=day,minutes=j*12)
    product,series,fw=[('A7 控制板','A7','v2.6.1'),('M2 驱动板','M2','v1.8.3'),('S4 采集板','S4','v3.2.0')][i%3]
    batch=f'{series}-12{day//5+1:02d}'
    operator=['工号 05','工号 12','工号 16'][day%3]
    def event(offset,kind,station,result,error='',version=fw,desc=''):
        rec=[sn,product,batch,kind,stamp(t+dt.timedelta(minutes=offset)),station,result,version,error,operator,desc]
        rows.append(rec);by_sn[sn].append(rec)
        return rec
    if i%69==0:event(-1,'烧录','烧录 01','FAIL','写入超时')
    if i==420:
        event(0,'烧录','烧录 01','FAIL','写入超时','v3.2.0')
        continue
    if i not in (405,):
        event(0,'烧录','烧录 01','PASS')
    if i==418:continue
    ictbad=i%41==0
    event(2,'测试','ICT-01','FAIL' if ictbad else 'PASS','开路' if ictbad else '')
    if ictbad:
        if i%82==0:continue
        event(4,'测试','ICT-01','PASS',desc='复测')
    fct='FCT-02' if j%2 else 'FCT-01'
    failed=i in (404,408,410,412,415,416,417,419) or (i<400 and rng.random()<[.16,.10,.07,.12,.04,.10,.05][day%7])
    defect=rng.choice(['通信超时','电压越限','启动异常','接口接触','通信超时','电压越限','采样偏差']) if failed else ''
    if i in (408,415,416,417,419):defect={408:'通信超时',415:'电压越限',416:'接口接触',417:'通信超时',419:'采样偏差'}[i]
    first=event(6,'测试',fct,'FAIL' if failed else 'PASS',defect,fw if i!=402 else 'v0.9.1')
    if i==417:
        addition=first.copy();addition[4]=stamp(t+dt.timedelta(minutes=70));addition[6]='PASS';addition[8]='';addition[-1]='返修后复测'
        retest.append(addition)
    if failed and ((i<400 and rng.random()>.15) or i in (408,416)):
        event(1440+18 if i<390 and i%4==0 else 47,'测试',fct,'PASS',desc='复测')
    if i==403:event(12,'烧录','烧录 01','PASS',version='v1.8.4',desc='新版本，待复测')
rows.sort(key=lambda r:r[4])
write('生产记录.csv',rows)
write('复测补录.csv',retest)
write('空白模板.csv',[])
bad=[rows[0],rows[0][:7]+['v9.9.9']+rows[0][8:],['']+rows[0][1:],['PENDING-1']+rows[0][1:4]+['2026-02-30 10:00:00']+rows[0][5:],['00000112','试样','LAB-01','测试','2026-12-15 07:00:00','FCT-03','FAIL','','接口接触','工号 14','含逗号, 需复核']]
write('重复与异常.csv',bad)
xlsx('分站样表.xlsx',[('烧录记录',[r for r in rows if r[3]=='烧录'][:12]),('测试记录',[r for r in rows if r[3]=='测试'][:24])])
# Independent reference counts. No product code.
def calc(group):
    stations=collections.defaultdict(list)
    for r in sorted(group,key=lambda r:r[4]):
        if r[3]=='测试':stations[(r[0],r[5])].append(r[6])
    sns={k[0] for k in stations}
    badfirst={s for (s,k),v in stations.items() if v[0]!='PASS'}
    badlast={s for (s,k),v in stations.items() if v[-1]!='PASS'}
    repeat={s for (s,k),v in stations.items() if len(v)>1}
    return (len(sns),len(sns-badfirst),len(sns-badlast),len(repeat))
tested={r[0] for r in rows if r[3]=='测试'}
result={'rows':len(rows),'sn':len(by_sn),'flash':sum(r[3]=='烧录' for r in rows),'total':calc(rows),'after':calc(rows+retest),'testFails':sum(r[3]=='测试' and r[6]=='FAIL' for r in rows)}
for n,idx in (('batch',2),('station',5),('product',1)):
    result[n]={s:calc([r for r in rows if r[idx]==s]) for s in sorted({r[idx] for r in rows if r[3]=='测试'})}
cohort={s:min(r[4][:10] for r in by_sn[s] if r[3]=='测试') for s in tested}
result['day']={k:calc([r for r in rows if cohort.get(r[0])==k]) for k in sorted(set(cohort.values()))}
(p/'tests'/'sample-oracle.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
print(result)
