using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Packaging;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Xml;

namespace Pulse
{
    internal partial class PanelApp
    {
        string DisplayFile {get {return Path.Combine(Path.GetDirectoryName(priceFile),"display.v2");}}
        void LoadViewOptions()
        {
            hiddenColumns.Clear(); hiddenColumns.Add(8); hiddenColumns.Add(9);
            try {
                if(!File.Exists(DisplayFile))return;
                var f=File.ReadAllLines(DisplayFile);
                int size,combo;
                if(f.Length<5 || !Int32.TryParse(f[0],out size) || !Int32.TryParse(f[1],out combo) ||
                    size<0 || size>2 || combo<0 || combo>2)return;
                var hidden=f[4].Split(new[]{','},StringSplitOptions.RemoveEmptyEntries).Select(Int32.Parse).ToArray();
                if(hidden.Any(k=>k<1 || k>9) || hidden.Length>8)return;
                themeSize=size;tokenFormat=combo;rails=f[2]=="1";hideZero=f[3]=="1";
                hiddenColumns.Clear();foreach(int k in hidden)hiddenColumns.Add(k);
                int next;
                if(f.Length>5 && Int32.TryParse(f[5],out next) && new[]{1,2,5,10}.Contains(next)){
                    interval=next;timer.Interval=TimeSpan.FromSeconds(next);
                }
                if(f.Length>6){
                    var slots=f[6].Split(',').Select(Int32.Parse).ToArray();
                    if(slots.Length>=1 && slots.Length<=5 && slots.All(i=>i>=0 && i<SlotNames.Length) && slots.Distinct().Count()==slots.Length){
                        slotOrder.Clear();slotOrder.AddRange(slots);
                        foreach(var v in capsules)AssembleSlots(v);
                    }
                }
            }catch(Exception){ /* Use the default table if a setting has become unreadable. */ }
        }
        void SaveViewOptions()
        {
            try{
                Directory.CreateDirectory(Path.GetDirectoryName(DisplayFile));
                File.WriteAllLines(DisplayFile,new[]{themeSize.ToString(),tokenFormat.ToString(),rails?"1":"0",hideZero?"1":"0",
                    String.Join(",",hiddenColumns),interval.ToString(),String.Join(",",slotOrder)});
            }catch(Exception){ExportMessage("显示设置暂时仅对本次运行生效。");}
        }
        void ExportMessage(string text)
        {
            var footer=El<TextBlock>("FootLeft");
            if(footer!=null)footer.Text=text;
        }
        void CopyReport(string text)
        {
            try{Clipboard.SetText(text);ExportMessage("已复制到剪贴板");}
            catch(Exception){ExportMessage("无法访问剪贴板，请稍后重试。");}
        }
        static object[] DetailValues(DetailRow r)
        {
            return new object[]{r.Number,r.Turn,CallTime(r.Time,true),r.Model,r.Input,r.Cached,r.Input-r.Cached,r.Reasoning,r.Other,
                r.Output,r.Input+r.Output,r.Ratio<0?null:(object)Math.Round(r.Ratio,3),r.Seconds>0?(object)r.Seconds:null,
                r.First>0?(object)r.First:null,r.Speed<0?null:(object)Math.Round(r.Speed,4),r.Price,FirstExplanation(r)};
        }
        static readonly object[] DetailHeader={"步序","轮次","本地时间","模型","输入","缓存输入","未缓存输入","思考","其余输出","总输出",
            "总用量","缓存率 (%)","计时 (s)","首字估算 (s)","均速估算 (tok/s)","费用估算 (USD)","首字说明"};
        static string SafeScalar(object value)
        {
            string text=Convert.ToString(value,CultureInfo.InvariantCulture)??"";
            var valid=new StringBuilder();
            for(int i=0;i<text.Length && valid.Length<32000;i++){
                char ch=text[i];
                if(Char.IsSurrogatePair(text,i)){valid.Append(ch).Append(text[++i]);continue;}
                if(XmlConvert.IsXmlChar(ch))valid.Append(ch);
            }
            return valid.ToString();
        }
        static string FormatReport(IEnumerable<DetailRow> calls,bool markdown)
        {
            var sb=new StringBuilder();
            foreach(var row in new[]{DetailHeader}.Concat(calls.Select(DetailValues))){
                var text=row.Select(v=>{
                    string s=SafeScalar(v).Replace("\r"," ").Replace("\n"," ");
                    if(markdown)return s.Replace("|","\\|").Replace("<","&lt;").Replace(">","&gt;");
                    if(v is string && s.TrimStart().Length>0 && "=+-@".IndexOf(s.TrimStart()[0])>=0)s="'"+s;
                    return "\""+s.Replace("\"","\"\"")+"\"";
                });
                sb.AppendLine(markdown?"| "+String.Join(" | ",text)+" |":String.Join(",",text));
                if(markdown && row==DetailHeader)sb.AppendLine("|"+String.Concat(Enumerable.Repeat(" --- |",DetailHeader.Length)));
            }
            return sb.ToString();
        }
        const string SheetNS="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string OfficeNS="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        static void WriteSheet(PackagePart part,IEnumerable<object[]> rows,int[] widths)
        {
            using(var stream=part.GetStream(FileMode.Create,FileAccess.Write))
            using(var xml=XmlWriter.Create(stream,new XmlWriterSettings{Encoding=new UTF8Encoding(false)})){
                xml.WriteStartElement("worksheet",SheetNS);
                xml.WriteStartElement("sheetViews");xml.WriteStartElement("sheetView");xml.WriteAttributeString("workbookViewId","0");
                xml.WriteStartElement("pane");xml.WriteAttributeString("ySplit","1");xml.WriteAttributeString("topLeftCell","A2");
                xml.WriteAttributeString("state","frozen");xml.WriteAttributeString("activePane","bottomLeft");xml.WriteEndElement();
                xml.WriteEndElement();xml.WriteEndElement();
                xml.WriteStartElement("cols");
                for(int i=0;i<widths.Length;i++){
                    xml.WriteStartElement("col");xml.WriteAttributeString("min",(i+1).ToString());
                    xml.WriteAttributeString("max",(i+1).ToString());xml.WriteAttributeString("width",widths[i].ToString());
                    xml.WriteAttributeString("customWidth","1");xml.WriteEndElement();
                }
                xml.WriteEndElement();
                xml.WriteStartElement("sheetData");
                int n=0;
                foreach(var row in rows){
                    n++;
                    xml.WriteStartElement("row");xml.WriteAttributeString("r",n.ToString());
                    for(int i=0;i<row.Length;i++){
                        if(row[i]==null)continue;
                        xml.WriteStartElement("c");xml.WriteAttributeString("r",((char)('A'+i)).ToString()+n);
                        if(row[i] is string){
                            xml.WriteAttributeString("t","inlineStr");xml.WriteStartElement("is");
                            xml.WriteElementString("t",SafeScalar(row[i]));xml.WriteEndElement();
                        }else xml.WriteElementString("v",SafeScalar(row[i]));
                        xml.WriteEndElement();
                    }
                    xml.WriteEndElement();
                }
                xml.WriteEndElement();
                xml.WriteStartElement("autoFilter");xml.WriteAttributeString("ref","A1:"+((char)('A'+widths.Length-1))+n.ToString());
                xml.WriteEndElement();xml.WriteEndElement();
            }
        }
        static PackagePart AddSheetPart(Package file,string path,string type)
        {
            var uri=PackUriHelper.CreatePartUri(new Uri(path,UriKind.Relative));
            return file.CreatePart(uri,"application/vnd.openxmlformats-officedocument.spreadsheetml."+type+"+xml",CompressionOption.Normal);
        }
        void WriteWorkbook(string path,List<DetailRow> rows)
        {
            using(var package=Package.Open(path,FileMode.Create,FileAccess.ReadWrite)){
                var book=AddSheetPart(package,"/xl/workbook.xml","sheet.main");
                package.CreateRelationship(book.Uri,TargetMode.Internal,OfficeNS+"/officeDocument");
                string[] titles={"调用明细","按模型汇总","按日汇总"};
                var parts=new List<PackagePart>();
                for(int index=1;index<=titles.Length;index++){
                    var part=AddSheetPart(package,"/xl/worksheets/sheet"+index+".xml","worksheet");
                    parts.Add(part);
                    book.CreateRelationship(PackUriHelper.GetRelativeUri(book.Uri,part.Uri),TargetMode.Internal,OfficeNS+"/worksheet","rId"+index);
                }
                using(var stream=book.GetStream(FileMode.Create,FileAccess.Write))
                using(var xml=XmlWriter.Create(stream,new XmlWriterSettings{Encoding=new UTF8Encoding(false)})){
                    xml.WriteStartElement("workbook",SheetNS);
                    xml.WriteAttributeString("xmlns","r",null,OfficeNS);
                    xml.WriteStartElement("sheets");
                    for(int i=0;i<titles.Length;i++){
                        xml.WriteStartElement("sheet");xml.WriteAttributeString("name",titles[i]);
                        xml.WriteAttributeString("sheetId",(i+1).ToString());
                        xml.WriteAttributeString("r","id",OfficeNS,"rId"+(i+1));xml.WriteEndElement();
                    }
                    xml.WriteEndElement();xml.WriteEndElement();
                }
                WriteSheet(parts[0],new[]{DetailHeader}.Concat(rows.Select(DetailValues)),
                    new[]{10,10,24,28,16,16,16,12,14,14,17,15,13,15,20,19,66});
                for(int i=1;i<3;i++){
                    var head=new object[]{i==1?"模型":"本地日期","调用","输入","缓存输入","未缓存输入","思考","其余输出",
                        "总输出","总用量","缓存率 (%)","费用估算 (USD)"};
                    var groups=rows.GroupBy(r=>i==1?r.Model:r.Time==DateTime.MinValue?Dash:r.Time.ToString("yyyy-MM-dd")).OrderBy(g=>g.Key);
                    var summary=groups.Select(g=>{
                        var total=Compose(g.SelectMany(r=>r.Calls).ToArray(),0,0);
                        return new object[]{g.Key,total.Calls.Length,total.Input,total.Cached,total.Input-total.Cached,total.Reasoning,total.Other,
                            total.Output,total.Input+total.Output,total.Ratio<0?null:(object)Math.Round(total.Ratio,3),total.Price};
                    });
                    WriteSheet(parts[i],new[]{head}.Concat(summary),new[]{30,13,18,18,18,16,16,16,20,16,20});
                }
            }
        }
        void ExportRows(List<DetailRow> rows,string type)
        {
            var chooseFile=new Microsoft.Win32.SaveFileDialog{FileName="Pulse-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"."+type,
                Filter=type=="xlsx"?"Excel 工作簿|*.xlsx":"CSV 表格|*.csv",DefaultExt="."+type,AddExtension=true,OverwritePrompt=true};
            if(chooseFile.ShowDialog(w)!=true)return;
            string temp=chooseFile.FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                if(type=="xlsx")WriteWorkbook(temp,rows);
                else File.WriteAllText(temp,FormatReport(rows,false),new UTF8Encoding(true));
                if(File.Exists(chooseFile.FileName))File.Replace(temp,chooseFile.FileName,null);
                else File.Move(temp,chooseFile.FileName);
                ExportMessage("已导出 "+rows.Count+" 条调用记录");
            }catch(Exception){ExportMessage("导出失败，请检查目标文件是否已打开。");}
            finally{try{if(File.Exists(temp))File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
        }
        void AddExports(StackPanel menu,List<DetailRow> rows)
        {
            if(rows.Count==0)return;
            menu.Children.Add(new Border{Background=B("#47474D"),Height=1,Margin=new Thickness(8,5,8,5)});
            menu.Children.Add(PopItem("复制 Markdown · "+rows.Count+" 步",false,()=>CopyReport(FormatReport(rows,true))));
            menu.Children.Add(PopItem("导出 Excel 工作簿",false,()=>ExportRows(rows,"xlsx")));
            menu.Children.Add(PopItem("导出 CSV 明细",false,()=>ExportRows(rows,"csv")));
        }
    }
}
