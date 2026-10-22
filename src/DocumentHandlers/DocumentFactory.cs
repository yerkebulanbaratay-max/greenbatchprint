using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using GreenBatchPrint.Models;
using GreenBatchPrint.Settings;
using GreenBatchPrint.Infrastructure;
using MimeKit;

namespace GreenBatchPrint.DocumentHandlers;
public interface IDocumentHandler
{
    bool Accepts(string extension);
    IPageSource Open(DocumentItem item,PrintSettings settings,AppSettings app,CancellationToken token);
}
public sealed class DocumentFactory
{
    private readonly IDocumentHandler[] _handlers=[new PdfHandler(),new ImageHandler(),new XpsHandler(),new TextHandler(),new ConversionHandler()];
    public static readonly HashSet<string> Extensions=new(
        ".pdf .png .jpg .jpeg .bmp .gif .tif .tiff .webp .heic .heif .avif .ico .emf .wmf .doc .docx .docm .odt .xls .xlsx .xlsm .ods .ppt .pptx .pps .ppsx .odp .txt .log .csv .ini .json .xml .rtf .html .htm .mht .mhtml .xhtml .svg .md .eml .msg .xps .oxps .zip .dwg .dxf .vsd .vsdx".Split(' '),StringComparer.OrdinalIgnoreCase);
    public IPageSource Open(DocumentItem item,PrintSettings s,AppSettings app,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!File.Exists(item.Path))throw new FileNotFoundException("Файл не найден.",item.Path);
        var ext=Path.GetExtension(item.Path).ToLowerInvariant();
        return (_handlers.FirstOrDefault(h=>h.Accepts(ext))??throw new NotSupportedException("Нет обработчика формата "+ext)).Open(item,s,app,token);
    }
}
public sealed class PdfHandler : IDocumentHandler
{
    public bool Accepts(string e)=>e==".pdf";
    public IPageSource Open(DocumentItem i,PrintSettings s,AppSettings a,CancellationToken t)=>new PdfSource(i.Path,i.Password);
}
public sealed class ImageHandler : IDocumentHandler
{
    public bool Accepts(string e)=>".png .jpg .jpeg .bmp .gif .tif .tiff .webp .heic .heif .avif .ico".Split(' ').Contains(e);
    public IPageSource Open(DocumentItem i,PrintSettings s,AppSettings a,CancellationToken t)=>new ImageSource(i.Path);
}
public sealed class XpsHandler : IDocumentHandler
{
    public bool Accepts(string e)=>e is ".xps" or ".oxps";
    public IPageSource Open(DocumentItem i,PrintSettings s,AppSettings a,CancellationToken t)=>new XpsSource(Path.GetExtension(i.Path).Equals(".oxps",StringComparison.OrdinalIgnoreCase)?OpenXps.Normalize(i.Path):i.Path);
}
public sealed class TextHandler : IDocumentHandler
{
    public bool Accepts(string e)=>".txt .log .ini .json .xml".Split(' ').Contains(e);
    public static string ReadText(string path)
    {
        var bytes=File.ReadAllBytes(path);
        if(bytes.Take(3).SequenceEqual(new byte[]{0xef,0xbb,0xbf}))return Encoding.UTF8.GetString(bytes,3,bytes.Length-3);
        if(bytes.Length>=2&&bytes[0]==255&&bytes[1]==254)return Encoding.Unicode.GetString(bytes,2,bytes.Length-2);
        if(bytes.Length>=2&&bytes[0]==254&&bytes[1]==255)return Encoding.BigEndianUnicode.GetString(bytes,2,bytes.Length-2);
        try{return new UTF8Encoding(false,true).GetString(bytes);}catch(DecoderFallbackException){Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(1251).GetString(bytes);}
    }
    public IPageSource Open(DocumentItem i,PrintSettings s,AppSettings a,CancellationToken t)=>new TextSource(ReadText(i.Path));
}
public sealed class ConversionHandler : IDocumentHandler
{
    public bool Accepts(string e)=>DocumentFactory.Extensions.Contains(e)&&e!=".zip";
    public IPageSource Open(DocumentItem item,PrintSettings s,AppSettings app,CancellationToken token)
    {
        var fi=new FileInfo(item.Path);
        var fingerprint=$"{item.Path}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}|{s.OfficeEngine}|{s.ExcelGrid}|{s.ExcelHeadings}|{s.ExcelComments}|{s.ExcelWholeSheet}|{s.ExcelFitWidth}|{s.WordMarkup}|{s.WordFields}";
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
        string dir=Path.Combine(Store.Cache,"convert-"+key);Directory.CreateDirectory(dir);
        string cached=Path.Combine(dir,"ready.pdf");
        if(File.Exists(cached))return new PdfSource(cached);
        string ext=Path.GetExtension(item.Path).ToLowerInvariant(),input=item.Path;
        if(ext is ".eml" or ".msg" or ".html" or ".htm" or ".xhtml" or ".mht" or ".mhtml" or ".md" or ".csv")
        {
            string html=ext switch
            {
                ".eml"=>MailHtml(item.Path),
                ".msg"=>MsgHtml(item.Path),
                ".mht" or ".mhtml"=>MimeMessage.Load(item.Path).HtmlBody??throw new InvalidDataException("MHTML не содержит HTML."),
                ".md"=>Markdig.Markdown.ToHtml(TextHandler.ReadText(item.Path)),
                ".csv"=>CsvHtml(TextHandler.ReadText(item.Path)),
                _=>TextHandler.ReadText(item.Path)
            };
            input=Path.Combine(dir,"content.html");File.WriteAllText(input,Sanitize(html),Encoding.UTF8);
        }
        string pdf=ext is ".dwg" or ".vsd" or ".vsdx"?OfficeConverter.ConvertDrawing(input,dir,token):OfficeConverter.Convert(input,dir,s,app,token);
        File.Copy(pdf,cached,true);return new PdfSource(cached);
    }
    public static string MailHtml(string path)
    {
        var msg=MimeMessage.Load(path);
        var header=$"<h2>{WebUtility.HtmlEncode(msg.Subject)}</h2><p>От: {WebUtility.HtmlEncode(msg.From.ToString())}<br>Кому: {WebUtility.HtmlEncode(msg.To.ToString())}<br>Дата: {msg.Date:g}</p><hr>";
        string body=msg.HtmlBody??"<pre>"+WebUtility.HtmlEncode(msg.TextBody??"")+"</pre>";
        foreach(var part in msg.BodyParts.OfType<MimePart>().Where(p=>!string.IsNullOrEmpty(p.ContentId)&&p.ContentType.MimeType.StartsWith("image/")))
        {
            if(part.Content==null)continue;
            using var ms=new MemoryStream();part.Content.DecodeTo(ms);
            body=body.Replace("cid:"+part.ContentId,"data:"+part.ContentType.MimeType+";base64,"+Convert.ToBase64String(ms.ToArray()),StringComparison.OrdinalIgnoreCase);
        }
        return header+body;
    }
    public static string MsgHtml(string path)
    {
        using var msg=new MsgReader.Outlook.Storage.Message(path);
        return $"<h2>{WebUtility.HtmlEncode(msg.Subject)}</h2><p>От: {WebUtility.HtmlEncode(msg.Sender?.Email)}<br>Дата: {msg.SentOn}</p><hr>"+(msg.BodyHtml??"<pre>"+WebUtility.HtmlEncode(msg.BodyText??"")+"</pre>");
    }
    public static string Sanitize(string html)
    {
        var doc=new HtmlAgilityPack.HtmlDocument();doc.LoadHtml(html);
        foreach(var n in doc.DocumentNode.Descendants().ToArray())
        {
            if(new[]{"script","iframe","object","embed","link","base","form","video","audio"}.Contains(n.Name.ToLowerInvariant())){n.Remove();continue;}
            foreach(var attr in n.Attributes.ToArray())
            {
                string name=attr.Name.ToLowerInvariant(),value=WebUtility.HtmlDecode(attr.Value).Trim();
                if(name.StartsWith("on")||name is "srcset" or "action"||name=="http-equiv"||((name is "src" or "href" or "background" or "xlink:href")&&!value.StartsWith("data:image/",StringComparison.OrdinalIgnoreCase)&&!value.StartsWith('#')))
                    n.Attributes.Remove(attr);
                else if(name=="style")attr.Value=CleanCss(value);
            }
            if(n.Name=="style")n.InnerHtml=CleanCss(n.InnerHtml);
            if(n.Name=="meta")n.Remove();
        }
        return "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><style>body{font-family:Arial,sans-serif}table{border-collapse:collapse;width:100%}th,td{border:1px solid #888;padding:4px}thead{display:table-header-group}pre{white-space:pre-wrap}</style></head><body>"+doc.DocumentNode.InnerHtml+"</body></html>";
    }
    private static string CleanCss(string css)=>Regex.Replace(Regex.Replace(css,@"@import[^;]*;","",RegexOptions.IgnoreCase),@"url\s*\([^)]*\)","none",RegexOptions.IgnoreCase);
    private static string CsvHtml(string text)
    {
        using var parser=new Microsoft.VisualBasic.FileIO.TextFieldParser(new StringReader(text)){HasFieldsEnclosedInQuotes=true};
        var first=text.Split('\n').FirstOrDefault()??"";
        parser.SetDelimiters(first.Count(c=>c==';')>first.Count(c=>c==',')?";":",");
        var html=new StringBuilder("<table>");bool head=true;
        while(!parser.EndOfData)
        {
            string tag=head?"th":"td";if(head)html.Append("<thead>");
            html.Append("<tr>");foreach(var cell in parser.ReadFields()??[])html.Append($"<{tag}>{WebUtility.HtmlEncode(cell)}</{tag}>");
            html.Append("</tr>");if(head){html.Append("</thead><tbody>");head=false;}
        }
        return html.Append("</tbody></table>").ToString();
    }
}
