using System;
using System.IO;
using System.Text;
using System.Collections.Generic;

namespace BoardTrace
{
    internal static class TextRows
    {
        private static string Decode(byte[] data,RawTable table)
        {
            bool Starts(params byte[] prefix)
            {
                if (prefix.Length>data.Length) return false;
                for(int j=0;j<prefix.Length;j++) if(data[j]!=prefix[j]) return false;
                return true;
            }
            int n=0;
            Encoding enc;
            if(Starts(0xEF,0xBB,0xBF)){n=3;enc=new UTF8Encoding(false,true);}
            else if(Starts(0xFF,0xFE,0,0)){n=4;enc=new UTF32Encoding(false,false,true);}
            else if(Starts(0,0,0xFE,0xFF)){n=4;enc=new UTF32Encoding(true,false,true);}
            else if(Starts(0xFF,0xFE)){n=2;enc=new UnicodeEncoding(false,false,true);}
            else if(Starts(0xFE,0xFF)){n=2;enc=new UnicodeEncoding(true,false,true);}
            else enc=new UTF8Encoding(false,true);
            try
            {
                try{table.EncodingName=enc.WebName.ToUpperInvariant();return enc.GetString(data,n,data.Length-n);}
                catch(DecoderFallbackException) when(n==0)
                {
                    enc=Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
                    table.EncodingName="GB18030";
                    return enc.GetString(data);
                }
            }
            catch(DecoderFallbackException ex){throw new InvalidDataException("文本编码无法识别，请另存为 UTF-8。",ex);}
        }
        private static char Delimiter(string text,string ext,ref int start,ref int first)
        {
            if(text.Length>=6 && text.StartsWith("sep=",StringComparison.OrdinalIgnoreCase)
                && ",;\t".IndexOf(text[4])>=0 && (text[5]=='\r'||text[5]=='\n'))
            {
                start=text[5]=='\r'&&text.Length>6&&text[6]=='\n'?7:6;
                first=2;
                return text[4];
            }
            if(ext.Equals(".tsv",StringComparison.OrdinalIgnoreCase)) return '\t';
            // Count separators outside quoted fields in the first multi-column row.
            int comma=0,tab=0,semi=0;
            bool quoted=false;
            for (int p=0;p<text.Length;p++)
            {
                char c=text[p];
                if(c=='"')
                {
                    if(quoted&&p+1<text.Length&&text[p+1]=='"') p++;
                    else quoted=!quoted;
                }
                else if(!quoted)
                {
                    if(c=='\t') tab++;
                    if(c==',') comma++;
                    if(c==';') semi++;
                    if((c=='\r'||c=='\n') && comma+tab+semi>0) break;
                }
            }
            if(tab>comma&&tab>=semi) return '\t';
            return semi>comma?';':',';
        }
        internal static void Read(byte[] data,string ext,RawTable target)
        {
            string text=Decode(data,target);
            int start=0,physical=1;
            char delim=Delimiter(text,ext,ref start,ref physical);
            int source=physical;
            bool quoted=false,afterQuote=false;
            var cells=new List<string>();
            var field=new StringBuilder();
            void Append(char c)
            {
                if(field.Length>=Intake.TextLimit) throw new InvalidDataException("第 "+source+" 行字段过长。");
                field.Append(c);
            }
            void EndField()
            {
                if(cells.Count>=Intake.ColumnLimit) throw new InvalidDataException("第 "+source+" 行列数超过 256。");
                cells.Add(field.ToString());
                field.Clear();
                afterQuote=false;
            }
            void EndLine()
            {
                EndField();
                target.Add(new SourceLine(source,cells.ToArray()),false);
                cells.Clear();
            }
            for(int p=start;p<text.Length;p++)
            {
                char c=text[p];
                if(quoted)
                {
                    if(c=='"')
                    {
                        if(p+1<text.Length&&text[p+1]=='"'){Append('"');p++;}
                        else {quoted=false;afterQuote=true;}
                    }
                    else
                    {
                        Append(c);
                        if(c=='\r'||c=='\n')
                        {
                            physical++;
                            if(c=='\r'&&p+1<text.Length&&text[p+1]=='\n') {Append('\n');p++;}
                        }
                    }
                }
                else if(c==delim) EndField();
                else if(c=='\r'||c=='\n')
                {
                    EndLine();
                    if(c=='\r'&&p+1<text.Length&&text[p+1]=='\n') p++;
                    source=++physical;
                }
                else if(afterQuote)
                {
                    if(c!=' '&&c!='\t') throw new InvalidDataException("第 "+source+" 行引号后有非法字符。");
                }
                else if(c=='"')
                {
                    if(field.Length!=0) throw new InvalidDataException("第 "+source+" 行引号位置错误。字段里的双引号需要成对写入。");
                    quoted=true;
                }
                else Append(c);
            }
            if(quoted) throw new InvalidDataException("第 "+source+" 行有未闭合的引号。");
            if(cells.Count!=0||field.Length!=0||afterQuote) EndLine();
        }
    }
}