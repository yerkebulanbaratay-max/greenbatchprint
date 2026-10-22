using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using GreenBatchPrint.Models;
using GreenBatchPrint.Settings;
using GreenBatchPrint.DocumentHandlers;
using MimeKit;
namespace GreenBatchPrint.Services;
public static class FileImporter
{
    private static bool Excluded(string path,AppSettings app)=>app.Exclude.Split(';',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Any(mask=>Regex.IsMatch(Path.GetFileName(path),"^"+Regex.Escape(mask).Replace("\\*",".*").Replace("\\?",".")+"$",RegexOptions.IgnoreCase));
    public static IEnumerable<DocumentItem> Expand(IEnumerable<string> paths,AppSettings app,Action<string> error,CancellationToken token,int depth=0)
    {
        if(depth>32){error("Слишком глубокая вложенность архивов или писем: более 32 уровней.");yield break;}
        foreach(string raw in paths)
        {
            token.ThrowIfCancellationRequested();string path=Path.GetFullPath(raw);
            if(Directory.Exists(path))
            {
                IEnumerable<string> files;
                try{files=Directory.EnumerateFiles(path,"*",new EnumerationOptions{RecurseSubdirectories=app.Recursive,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint}).Order(StringComparer.OrdinalIgnoreCase).ToArray();}
                catch(Exception e){error(e.Message);continue;}
                foreach(var item in Expand(files.Where(p=>DocumentFactory.Extensions.Contains(Path.GetExtension(p))&&!Excluded(p,app)),app,error,token,depth))yield return item;
                continue;
            }
            if(!File.Exists(path)){error("Не найден файл: "+path);continue;}
            if(Path.GetExtension(path).Equals(".zip",StringComparison.OrdinalIgnoreCase))
            {
                List<DocumentItem> contents=[];
                try
                {
                    var info=new FileInfo(path);
                    string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path+info.Length+info.LastWriteTimeUtc.Ticks)));
                    string root=Path.Combine(Store.Cache,"zip-"+hash);Directory.CreateDirectory(root);
                    using var zip=ZipFile.OpenRead(path);
                    foreach(var entry in zip.Entries.OrderBy(e=>e.FullName,StringComparer.OrdinalIgnoreCase))
                    {
                        token.ThrowIfCancellationRequested();
                        if(string.IsNullOrEmpty(entry.Name)||Excluded(entry.Name,app)||!DocumentFactory.Extensions.Contains(Path.GetExtension(entry.Name)))continue;
                        string destination=Path.GetFullPath(Path.Combine(root,entry.FullName));
                        if(!destination.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||entry.FullName.Contains(':'))throw new InvalidDataException("Недопустимый путь внутри ZIP: "+entry.FullName);
                        if(entry.Length>new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace)throw new IOException("Недостаточно свободного места для ZIP.");
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        if(!File.Exists(destination)||new FileInfo(destination).Length!=entry.Length)
                        {
                            string tmp=destination+".extracting";
                            try
                            {
                                using(var input=entry.Open())using(var output=File.Create(tmp))
                                {
                                    var buffer=new byte[81920];int n;while((n=input.Read(buffer))>0){token.ThrowIfCancellationRequested();output.Write(buffer,0,n);}
                                }
                                File.Move(tmp,destination,true);
                            }finally{if(File.Exists(tmp))File.Delete(tmp);}
                        }
                        var item=Make(destination);item.ArchivePath=path;item.ArchiveEntry=entry.FullName;contents.Add(item);
                    }
                }catch(OperationCanceledException){throw;}catch(Exception e){error(Path.GetFileName(path)+": "+e.Message);}
                foreach(var item in contents)
                {
                    if(Path.GetExtension(item.Path).Equals(".zip",StringComparison.OrdinalIgnoreCase))
                    {
                        foreach(var child in Expand([item.Path],app,error,token,depth+1))yield return child;
                    }
                    else
                    {
                        yield return item;
                        if(app.Attachments)
                        {
                            List<string> attachments=[];
                            try{attachments=ExtractAttachments(item.Path);}catch(Exception e){error("Вложения: "+e.Message);}
                            foreach(var child in Expand(attachments.Where(p=>DocumentFactory.Extensions.Contains(Path.GetExtension(p))),app,error,token,depth+1))yield return child;
                        }
                    }
                }
                continue;
            }
            DocumentItem? direct=null;
            try{direct=Make(path);}catch(Exception e){error(path+": "+e.Message);}
            if(direct==null)continue;
            yield return direct;
            if(app.Attachments)
            {
                List<string> attachments=[];
                try{attachments=ExtractAttachments(path);}
                catch(Exception e){error("Вложения: "+e.Message);}
                foreach(var a in Expand(attachments.Where(p=>DocumentFactory.Extensions.Contains(Path.GetExtension(p))),app,error,token,depth+1))yield return a;
            }
        }
    }
    public static DocumentItem Make(string path)
    {
        var file=new FileInfo(path);return new(){Path=path,Bytes=file.Length,Modified=file.LastWriteTime};
    }
    private static List<string> ExtractAttachments(string path)
    {
        var ext=Path.GetExtension(path).ToLowerInvariant();
        if(ext is not ".eml" and not ".msg")return [];
        string dir=Path.Combine(Store.Cache,"mail-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        var result=new List<string>();
        string Destination(string name)
        {
            name=Path.GetFileName(name);foreach(char ch in Path.GetInvalidFileNameChars())name=name.Replace(ch,'_');
            return Path.Combine(dir,$"{result.Count+1:D3}-{(string.IsNullOrWhiteSpace(name)?"attachment":name)}");
        }
        if(ext==".eml")
        {
            var message=MimeMessage.Load(path);
            foreach(var attachment in message.Attachments)
            {
                string dest=Destination(attachment.ContentDisposition?.FileName??attachment.ContentType.Name??"attachment.eml");
                using var stream=File.Create(dest);
                if(attachment is MessagePart part)part.Message?.WriteTo(stream);
                else if(attachment is MimePart mime)mime.Content?.DecodeTo(stream);
                result.Add(dest);
            }
        }
        else
        {
            using var message=new MsgReader.Outlook.Storage.Message(path);
            foreach(var attachment in message.Attachments.OfType<MsgReader.Outlook.Storage.Attachment>())
            {
                string dest=Destination(attachment.FileName);File.WriteAllBytes(dest,attachment.Data);result.Add(dest);
            }
        }
        return result;
    }
}
