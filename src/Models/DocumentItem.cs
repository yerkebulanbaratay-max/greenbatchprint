using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace GreenBatchPrint.Models;
public class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Raise([CallerMemberName]string? name=null) => PropertyChanged?.Invoke(this,new(name));
    protected bool Set<T>(ref T field,T value,[CallerMemberName]string? name=null)
    { if(EqualityComparer<T>.Default.Equals(field,value)) return false; field=value; Raise(name); return true; }
}
public sealed class DocumentItem : Observable
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Path { get; set; } = "";
    public string ArchivePath { get; set; } = "";
    public string ArchiveEntry { get; set; } = "";
    public string Name => System.IO.Path.GetFileName(Path);
    public string Type => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
    public long Bytes { get; set; }
    public DateTime Modified { get; set; }
    public string SizeText => Bytes < 1048576 ? $"{Bytes/1024d:N0} КБ" : $"{Bytes/1048576d:N1} МБ";
    private bool _included=true; public bool Included { get=>_included; set=>Set(ref _included,value); }
    private int _pages; public int Pages { get=>_pages; set {Set(ref _pages,value);Raise(nameof(PagesText));} }
    public string PagesText => Pages==0?"—":Pages.ToString();
    private string _status="Ожидает"; public string Status { get=>_status; set=>Set(ref _status,value); }
    private string _error=""; public string Error { get=>_error; set=>Set(ref _error,value); }
    private string _copies=""; public string CopiesOverride {get=>_copies;set=>Set(ref _copies,value);}
    private string _range=""; public string RangeOverride {get=>_range;set=>Set(ref _range,value);}
    private string _tray=""; public string TrayOverride {get=>_tray;set=>Set(ref _tray,value);}
    public PrintSettings? Custom { get; set; }
    [JsonIgnore] public string Password { get; set; } = "";
    [JsonIgnore] public bool Submitted { get; set; }
    [JsonIgnore] public bool Failed { get; set; }
    public PrintSettings Effective(PrintSettings common)
    {
        var s=(Custom??common).Clone();
        if(!string.IsNullOrWhiteSpace(CopiesOverride))
        { if(!int.TryParse(CopiesOverride,out var c)||c<1) throw new ArgumentException($"{Name}: неверное число копий."); s.Copies=c; }
        if(!string.IsNullOrWhiteSpace(RangeOverride)) s.Range=RangeOverride;
        if(!string.IsNullOrWhiteSpace(TrayOverride)) s.Tray=TrayOverride;
        s.Validate(); return s;
    }
}
