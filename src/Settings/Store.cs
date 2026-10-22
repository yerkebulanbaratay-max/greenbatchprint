using System.Text;
using System.Text.Json;
using GreenBatchPrint.Models;
namespace GreenBatchPrint.Settings;
public static class Store
{
    public static readonly string Root=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GreenBatchPrint");
    public static readonly string Cache=System.IO.Path.Combine(Root,"Cache");
    public static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
    static Store(){Directory.CreateDirectory(Root);Directory.CreateDirectory(Cache);}
    public static T Read<T>(string path,T fallback)
    {
        if(!File.Exists(path)) return fallback;
        try {return JsonSerializer.Deserialize<T>(File.ReadAllText(path),Json)??fallback;}
        catch(Exception e){Logging.Journal.Write("Настройки",e.Message);return fallback;}
    }
    public static void Write<T>(string path,T value)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllText(temp,JsonSerializer.Serialize(value,Json),new UTF8Encoding(false));
        File.Move(temp,path,true);
    }
    public static AppSettings Load()=>Read(System.IO.Path.Combine(Root,"settings.json"),new AppSettings());
    public static void Save(AppSettings s)=>Write(System.IO.Path.Combine(Root,"settings.json"),s);
}
