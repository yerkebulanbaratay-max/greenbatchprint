using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using GreenBatchPrint.Settings;
namespace GreenBatchPrint.DocumentHandlers;
public static class OpenXps
{
    public static string Normalize(string path)
    {
        var info=new FileInfo(path);
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path+info.Length+info.LastWriteTimeUtc.Ticks)));
        string output=Path.Combine(Store.Cache,"oxps-"+key+".xps");
        if(File.Exists(output))return output;
        string temp=output+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var input=ZipFile.OpenRead(path))
            using(var target=ZipFile.Open(temp,ZipArchiveMode.Create))
            {
                foreach(var entry in input.Entries)
                {
                    if(entry.FullName.StartsWith("_xmlsignatures/",StringComparison.OrdinalIgnoreCase))continue;
                    var created=target.CreateEntry(entry.FullName,CompressionLevel.Optimal);
                    using var source=entry.Open();using var dest=created.Open();
                    string extension=Path.GetExtension(entry.FullName).ToLowerInvariant();
                    if(extension is ".fpage" or ".fdoc" or ".fdseq" or ".rels" or ".dict" or ".xml")
                    {
                        var xml=XDocument.Load(source,LoadOptions.PreserveWhitespace);
                        foreach(var element in xml.Descendants())
                        {
                            const string oxps="http://schemas.openxps.org/oxps/v1.0";
                            const string xps="http://schemas.microsoft.com/xps/2005/06";
                            if(element.Name.NamespaceName.StartsWith(oxps))element.Name=XName.Get(element.Name.LocalName,element.Name.NamespaceName.Replace(oxps,xps));
                            foreach(var attribute in element.Attributes().ToArray())
                            {
                                attribute.Value=attribute.Value.Replace(oxps,xps).Replace("application/oxps-","application/vnd.ms-package.xps-");
                                if(attribute.Name.NamespaceName.StartsWith(oxps))
                                {
                                    var replacement=new XAttribute(XName.Get(attribute.Name.LocalName,attribute.Name.NamespaceName.Replace(oxps,xps)),attribute.Value);
                                    attribute.Remove();element.Add(replacement);
                                }
                            }
                        }
                        xml.Save(dest);
                    }
                    else source.CopyTo(dest);
                }
            }
            File.Move(temp,output,true);return output;
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
