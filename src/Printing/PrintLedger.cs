using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using GreenBatchPrint.Logging;
using GreenBatchPrint.Settings;
namespace GreenBatchPrint.Printing;
public sealed record PrintedEntry(string Name,DateTime Time,string Printer);
// Remembers documents handed over to Windows. A document is recognised by content, so a
// renamed or moved copy is still found, and a Kaspi waybill also by its order number,
// because downloading the same waybill again may produce different bytes.
public sealed class PrintLedger
{
    private static readonly Regex Kaspi=new(@"^KASPI_SHOP-(\d+)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private readonly object _gate=new();
    private readonly string _file,_history,_cache;
    private Dictionary<string,PrintedEntry>? _entries;
    public PrintLedger():this(Path.Combine(Store.Root,"printed.json"),Path.Combine(Store.Root,"history.jsonl"),Store.Cache){}
    public PrintLedger(string file,string history,string cache){_file=file;_history=history;_cache=Path.GetFullPath(cache);}
    public static string[] Keys(string path)
    {
        var keys=new List<string>();
        var order=Kaspi.Match(Path.GetFileName(path));
        if(order.Success)keys.Add("kaspi:"+order.Groups[1].Value);
        try
        {
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            keys.Add("sha256:"+Convert.ToHexString(SHA256.HashData(stream)));
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){} // Opening the document reports the real error.
        return keys.ToArray();
    }
    public PrintedEntry? Find(IEnumerable<string> keys)
    {
        lock(_gate)
        {
            var entries=Load();
            return keys.Select(k=>entries.GetValueOrDefault(k)).Where(x=>x!=null).MaxBy(x=>x!.Time);
        }
    }
    public void Record(string path,string printer)
    {
        var keys=Keys(path);
        lock(_gate)
        {
            var entries=Load();var entry=new PrintedEntry(Path.GetFileName(path),DateTime.Now,printer);
            foreach(string key in keys)entries[key]=entry;
            Store.Write(_file,entries);
        }
    }
    private Dictionary<string,PrintedEntry> Load()
    {
        if(_entries!=null)return _entries;
        if(File.Exists(_file))return _entries=Store.Read(_file,new Dictionary<string,PrintedEntry>());
        var entries=new Dictionary<string,PrintedEntry>();
        if(File.Exists(_history))foreach(string line in File.ReadLines(_history))
        {
            try
            {
                using var doc=JsonDocument.Parse(line);var row=doc.RootElement;
                string path=row.GetProperty("File").GetString()??"";
                var entry=new PrintedEntry(Path.GetFileName(path),row.GetProperty("Time").GetDateTime(),row.GetProperty("Printer").GetString()??"");
                // Only the program's own cache is unchanged since printing; other files may have been edited.
                bool cached=Path.GetFullPath(path).StartsWith(_cache+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
                foreach(string key in Keys(path).Where(k=>cached||!k.StartsWith("sha256:")))entries[key]=entry;
            }
            catch(Exception e){Journal.Write("Журнал напечатанного","Пропущена строка истории: "+e.Message);}
        }
        Store.Write(_file,entries);
        return _entries=entries;
    }
}
