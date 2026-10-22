using System.Text;
using GreenBatchPrint.Settings;
namespace GreenBatchPrint.Logging;
public static class Journal
{
    private static readonly object Gate=new();
    public static event Action<string>? Added;
    public static string FilePath=>Path.Combine(Store.Root,"journal.log");
    public static void Write(string area,string text)
    {
        var line=$"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{area}] {text.Replace("\r"," ").Replace("\n"," ")}";
        lock(Gate) {try{File.AppendAllText(FilePath,line+Environment.NewLine,Encoding.UTF8);}catch{}}
        Added?.Invoke(line);
    }
    public static void History(object entry)
    {
        lock(Gate) File.AppendAllText(Path.Combine(Store.Root,"history.jsonl"),System.Text.Json.JsonSerializer.Serialize(entry)+Environment.NewLine,Encoding.UTF8);
    }
}
