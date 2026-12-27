using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace BoardTrace
{
    // Only BoardTrace event exports carry this precise schema. A leading apostrophe
    // in any other table, or in a non-indexed field, is regular user data.
    internal static class EventCsvDecoder
    {
        private const string Marker="BoardTrace_Events_V1";
        private static readonly string[] Schema={
            "序列号","产品","批次","类型","时间","工位","结果","固件版本","不良代码","操作员","备注",
            "源文件","工作表","源行","导入批号","记录号",Marker
        };

        internal static bool IsExport(string[] header,bool workbook)
        {
            if(!header.Any(h=>String.Equals(h?.Trim(),Marker,StringComparison.OrdinalIgnoreCase))) return false;
            if(workbook||!header.SequenceEqual(Schema,StringComparer.Ordinal))
                throw new InvalidDataException("BoardTrace 事件表结构已改变或格式不支持，请选择未经改列的原始事件 CSV。");
            return true;
        }

        internal static void Restore(SourceLine source)
        {
            string[] v=source.Text;
            // Physical blank lines are ignored. Empty delimited records have no valid marker.
            if(v.Length==1&&String.IsNullOrWhiteSpace(v[0])) return;
            InvalidDataException Invalid() => new InvalidDataException(
                "第 "+source.Row+" 行的 BoardTrace 事件标记或转义值无效，未导入。请使用原始事件 CSV。");
            if(v.Length!=Schema.Length) throw Invalid();
            string mark=v[Schema.Length-1];
            if(mark=="BT1") return;
            if(mark==null||mark.Length>42||!mark.StartsWith("BT1|",StringComparison.Ordinal)) throw Invalid();
            string[] keys=mark.Split('|');
            int last=0;
            for(int i=1;i<keys.Length;i++)
            {
                if(!Int32.TryParse(keys[i],NumberStyles.None,CultureInfo.InvariantCulture,out int n)
                    || n<=last || n>=Schema.Length || keys[i]!=n.ToString(CultureInfo.InvariantCulture)
                    || String.IsNullOrEmpty(v[n-1]) || v[n-1][0]!='\'') throw Invalid();
                // Restore exactly one protection character. Do not guess based on the remaining text.
                v[n-1]=v[n-1].Substring(1);
                last=n;
            }
        }
    }
}
