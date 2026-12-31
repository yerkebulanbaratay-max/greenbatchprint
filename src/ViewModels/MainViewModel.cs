using System.Collections.ObjectModel;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows;
using GreenBatchPrint.Models;
using GreenBatchPrint.Services;
using GreenBatchPrint.Printing;
using GreenBatchPrint.DocumentHandlers;
using GreenBatchPrint.Infrastructure;
using GreenBatchPrint.Settings;
using GreenBatchPrint.Logging;
using GreenBatchPrint.UI;
namespace GreenBatchPrint.ViewModels;
public sealed class MainViewModel : Observable
{
    public ObservableCollection<DocumentItem> Documents {get;}=[];
    public ObservableCollection<string> Printers {get;}=[];
    public ObservableCollection<string> Log {get;}=[];
    public AppSettings Settings {get;set;}=Store.Load();
    public QueueManager Queue {get;}=new();
    private readonly Dispatcher _ui=Application.Current.Dispatcher;
    private readonly SemaphoreSlim _prepare=new(1,1);
    private readonly SemaphoreSlim _watchSerial=new(1,1);
    private readonly DocumentFactory _factory=new();
    private readonly CancellationTokenSource _lifetime=new();
    private FolderMonitor? _watch;
    private bool _busy;public bool Busy{get=>_busy;private set{bool changed=Set(ref _busy,value);Raise(nameof(CanEdit));RaisePreviewNavigation();if(value)_previewCancel?.Cancel();else if(changed&&Selected!=null&&Preview==null)_=PreviewAsync();}}
    public bool CanEdit=>!Busy&&!Loading;
    private bool _loading;public bool Loading{get=>_loading;private set{bool changed=Set(ref _loading,value);Raise(nameof(CanEdit));RaisePreviewNavigation();if(value)_previewCancel?.Cancel();else if(changed&&Selected!=null&&Preview==null)_=PreviewAsync();}}
    private string _printer="";public string Printer{get=>_printer;set{bool changed=Set(ref _printer,value??"");if(!string.IsNullOrWhiteSpace(value))Settings.Printer=value;if(changed&&Selected!=null)_=PreviewAsync();}}
    private string _info="Готово";public string Info{get=>_info;set=>Set(ref _info,value);}
    // Text is kept as typed, so an unfinished "-0," is not replaced while editing.
    private readonly Dictionary<string,string> _badOffsets=new();
    private string Offset(double value,[System.Runtime.CompilerServices.CallerMemberName]string name="")=>_badOffsets.GetValueOrDefault(name)??value.ToString("0.###",System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
    private void SetOffset(string text,Action<double> apply,[System.Runtime.CompilerServices.CallerMemberName]string name="")
    {
        text=text.Trim();double value=0;
        if(text.Length>0&&(!double.TryParse(text.Replace(',','.'),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out value)||!double.IsFinite(value)))
        {_badOffsets[name]=text;Info="Смещение: введите число в миллиметрах, например -0,5.";return;}
        _badOffsets.Remove(name);apply(value);Info="Готово";_=PreviewAsync();
    }
    public string OffsetX{get=>Offset(Settings.Print.OffsetX);set=>SetOffset(value,x=>Settings.Print.OffsetX=x);}
    public string OffsetY{get=>Offset(Settings.Print.OffsetY);set=>SetOffset(value,x=>Settings.Print.OffsetY=x);}
    public string FeedY{get=>Offset(Settings.Print.FeedY);set=>SetOffset(value,x=>Settings.Print.FeedY=x);}
    public bool MergeJobs{get=>Settings.MergeJobs;set{Settings.MergeJobs=value;Raise();}}
    public void SettingsChanged()
    {_badOffsets.Clear();foreach(string name in new[]{nameof(OffsetX),nameof(OffsetY),nameof(FeedY),nameof(MergeJobs)})Raise(name);}
    private int _progress;public int Progress{get=>_progress;private set=>Set(ref _progress,value);}
    private string _sheets="Листов: —";public string Sheets{get=>_sheets;private set=>Set(ref _sheets,value);}
    private string _totals="Страниц: 0 · Файлов: 0";public string Totals{get=>_totals;private set=>Set(ref _totals,value);}
    private string _previewText="Предпросмотр";public string PreviewText{get=>_previewText;private set=>Set(ref _previewText,value);}
    private BitmapSource? _preview;public BitmapSource? Preview{get=>_preview;private set=>Set(ref _preview,value);}
    private DocumentItem? _selected;public DocumentItem? Selected{get=>_selected;set{if(Set(ref _selected,value)){PreviewIndex=0;_ = PreviewAsync();}}}
    public int PreviewIndex {get;set;}
    private int _previewVersion;
    private CancellationTokenSource? _previewCancel;
    private bool _previewLoading;
    public bool PreviewLoading{get=>_previewLoading;private set{Set(ref _previewLoading,value);RaisePreviewNavigation();}}
    private string _previewHint="Выберите документ для просмотра";
    public string PreviewHint{get=>_previewHint;private set=>Set(ref _previewHint,value);}
    public int PreviewCount{get;private set;}
    public int PreviewPage=>PreviewCount==0?0:PreviewIndex+1;
    public bool CanPreviewPage=>CanEdit&&!PreviewLoading&&PreviewCount>0;
    public bool CanPreviewPrevious=>CanPreviewPage&&PreviewIndex>0;
    public bool CanPreviewNext=>CanPreviewPage&&PreviewIndex+1<PreviewCount;
    public double PreviewWidth{get;private set;}=794;
    public double PreviewHeight{get;private set;}=1123;
    public Rect PreviewArea{get;private set;}
    public string PreviewPaper{get;private set;}="";
    private void RaisePreviewNavigation()
    {Raise(nameof(CanPreviewPage));Raise(nameof(CanPreviewPrevious));Raise(nameof(CanPreviewNext));Raise(nameof(PreviewPage));}
    private readonly Dictionary<string,int> _serviceCounts=new();
    private int ServiceCount(string title,string text)
    {
        string key=title+"\n"+text;
        if(_serviceCounts.TryGetValue(key,out int pages))return pages;
        using var source=new TextSource(text,title);pages=source.Count;
        if(_serviceCounts.Count>200)_serviceCounts.Clear();
        _serviceCounts[key]=pages;return pages;
    }
    public string WatchText=>_watch==null?"Наблюдать папку":"Остановить наблюдение";
    public string PauseText=>Queue.Paused?"Продолжить":"Пауза";
    public MainViewModel()
    {
        Journal.Added+=line=>_ui.BeginInvoke(()=>{Log.Add(line);if(Log.Count>2000)Log.RemoveAt(0);});
        Queue.Status+=(item,status,error)=>_ui.Invoke(()=>
        {
            item.Status=status;item.Error=error;
            if(Busy)Info=item.Name+" — "+status;
            if(status=="Передано в Windows"){item.Submitted=true;item.Failed=false;}
            if(status=="Ошибка")item.Failed=true;
        });
        Queue.Progress+=(done,total)=>_ui.BeginInvoke(()=>{Progress=total==0?0:done*100/total;Info=$"Обработано {done} из {total}";});
    }
    public async Task Initialize()
    {
        await RefreshPrinters();
        if(Settings.RestoreList)
        {
            var saved=Store.Read(Path.Combine(Store.Root,"queue.json"),new List<DocumentItem>());
            await RestoreList(saved);
        }
        UpdateTotals();
    }
    public async Task RefreshPrinters()
    {
        try
        {
            var list=await Sta.Run(PrinterService.List);
            Printers.Clear();foreach(string name in list.Names)Printers.Add(name);
            if(!Printers.Contains(Printer))Printer=Printers.Contains(Settings.Printer)?Settings.Printer:list.Default;
        }catch(Exception e){Error(e);}
    }
    private void Subscribe(DocumentItem item)=>item.PropertyChanged+=(_,args)=>
    {
        if(args.PropertyName is nameof(DocumentItem.Included) or nameof(DocumentItem.CopiesOverride) or nameof(DocumentItem.RangeOverride) or nameof(DocumentItem.TrayOverride) or nameof(DocumentItem.Pages))UpdateTotals();
        if(item==Selected&&args.PropertyName is nameof(DocumentItem.RangeOverride) or nameof(DocumentItem.TrayOverride))_ = PreviewAsync();
    };
    public async Task RestoreList(IEnumerable<DocumentItem> saved)
    {
        if(Busy||Loading)return;
        Documents.Clear();
        foreach(var item in saved)
        {
            item.Submitted=Queue.Jobs.Any(x=>x.Items().Contains(item.Id));item.Status=item.Submitted?"Передано в Windows":"Ожидает";item.Error="";item.Failed=false;
            // Paths refer to original files; missing entries remain visible with a useful error.
            Subscribe(item);Documents.Add(item);
        }
        await Analyze(Documents.ToArray());UpdateTotals();Save();Selected=Documents.FirstOrDefault();
    }
    public async Task Add(IEnumerable<string> paths)
    {
        if(Busy){Info="Дождитесь завершения текущей пачки.";return;}
        await _prepare.WaitAsync(_lifetime.Token);Loading=true;
        try
        {
            var expanded=await Task.Run(()=>FileImporter.Expand(paths,Settings,msg=>Journal.Write("Добавление",msg),_lifetime.Token).ToList());
            var known=Documents.Select(d=>d.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var fresh=expanded.Where(d=>known.Add(d.Path)).ToList();
            foreach(var d in fresh){Subscribe(d);Documents.Add(d);}
            await AnalyzeCore(fresh);Info=$"Добавлено: {fresh.Count}";Save();UpdateTotals();
        }
        catch(Exception e){Error(e);}
        finally{Loading=false;_prepare.Release();}
        if(Selected==null)Selected=Documents.FirstOrDefault();else await PreviewAsync();
    }
    public async Task Analyze(IEnumerable<DocumentItem> docs)
    {
        await _prepare.WaitAsync();Loading=true;
        try{await AnalyzeCore(docs.ToList());}
        finally{Loading=false;_prepare.Release();}
    }
    private async Task AnalyzeCore(IEnumerable<DocumentItem> docs)
    {
        var app=Settings.Clone();
        foreach(var item in docs)
        {
            if(_lifetime.IsCancellationRequested)break;
            item.Status="Анализ";Info="Анализ: "+item.Name;
            try
            {
                var s=item.Effective(app.Print);
                int pages=await Sta.Run(()=>{using var source=_factory.Open(item,s,app,_lifetime.Token);return source.Count;});
                var printed=app.WarnRepeat?await Task.Run(()=>Queue.Ledger.Find(PrintLedger.Keys(item.Path))):null;
                item.Pages=pages;item.Error="";item.Failed=false;item.Status=item.Submitted?"Передано в Windows":printed==null?"Готов":$"Печатался {printed.Time:dd.MM.yy}";
            }catch(Exception e){item.Failed=true;item.Status="Ошибка";item.Error=e.Message;Journal.Write(item.Name,e.Message);}
        }
        UpdateTotals();
    }
    public void UpdateTotals()
    {
        var docs=Documents.Where(d=>d.Included).ToArray();long pages=0,sheets=0;int unknown=0;
        var folders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var d in docs)
        {
            try
            {
                if(d.Pages==0){unknown++;continue;}
                var s=d.Effective(Settings.Print);pages+=(long)PageSelection.Parse(s,d.Pages).Length*s.Copies;sheets+=PageSelection.Sheets(s,d.Pages);
                if(s.Separators&&d!=docs[0])sheets+=ServiceCount("Разделитель",d.Name);
                string folder=Path.GetDirectoryName(d.Path)??"";
                if(s.FolderCovers&&folders.Add(folder))sheets+=ServiceCount("Папка",folder);
            }catch{unknown++;}
        }
        if(Settings.Print.Cover&&docs.Length>0)sheets+=ServiceCount("Титульный лист",QueueManager.CoverText(docs,0));
        if(Settings.Print.EndSheet&&docs.Length>0)sheets+=ServiceCount("Конец пачки",$"Конец пачки\n{DateTime.Now:g}");
        sheets*=Settings.Print.BatchRepeat;pages*=Settings.Print.BatchRepeat;
        Sheets=$"Листов: {sheets:N0}"+(unknown>0?" + ?":"");
        Totals=$"Страниц: {pages:N0} · Файлов: {docs.Length}"+(unknown>0?$" · Не рассчитано: {unknown}":"");
        if(Settings.PrintReport)Totals+=" · + отчёт";
    }
    public async Task Print(bool errorsOnly=false,IReadOnlyList<DocumentItem>? only=null)
    {
        if(Busy||Loading){Info="Дождитесь завершения подготовки или печати.";return;}
        var items=(only??Documents.Where(d=>d.Included&&(!errorsOnly||d.Failed)).ToArray()).ToArray();
        if(items.Length==0){Info="Нет документов для печати.";return;}
        if(string.IsNullOrWhiteSpace(Printer)){Info="Выберите принтер.";return;}
        try
        {
            if(_badOffsets.Count>0)throw new ArgumentException("Смещение: введите число в миллиметрах, например -0,5.");
            Settings.Print.Validate();
            Busy=true;Progress=0;
            if(Settings.WarnRepeat)
            {
                Info="Проверка повторной печати…";
                var repeats=await FindRepeats(items);
                if(repeats.Count>0)
                {
                    // Watched folders print unattended, so repeats are skipped there without a question.
                    var choice=only!=null?RepeatChoice.Skip:ConfirmRepeat?.Invoke(repeats.Select(x=>$"{x.Key.Name} — {x.Value}").ToArray(),items.Length)??RepeatChoice.Skip;
                    if(choice==RepeatChoice.Cancel){Info="Печать отменена.";return;}
                    if(choice==RepeatChoice.Skip)
                    {
                        foreach(var (d,reason) in repeats){d.Status="Пропущен: повтор";Journal.Write(d.Name,"Не отправлен на печать: "+reason+".");}
                        items=items.Where(d=>!repeats.ContainsKey(d)).ToArray();
                        if(items.Length==0){Info=$"Новых документов нет. Пропущено повторов: {repeats.Count}.";return;}
                    }
                }
            }
            foreach(var d in items){d.Submitted=false;d.Failed=false;d.Status="Ожидает";}
            Info="Подготовка пачки к печати…";Save();
            await Queue.Run(items,Settings,Printer);Info="Обработка пачки завершена. Физический результат проверяется на принтере.";
            if(Settings.RemoveSubmitted)foreach(var d in items.Where(d=>d.Submitted))Documents.Remove(d);
            if(Settings.ShowReport||items.Any(d=>d.Failed))ReportReady?.Invoke(string.Join(Environment.NewLine,items.Select(d=>$"{d.Name} — {d.Status}{(d.Error.Length>0?": "+d.Error:"")}")));
        }
        catch(Exception e){Error(e);}
        finally{Busy=false;Raise(nameof(PauseText));Save();UpdateTotals();}
    }
    private async Task<Dictionary<DocumentItem,string>> FindRepeats(DocumentItem[] items)=>await Task.Run(()=>
    {
        var repeats=new Dictionary<DocumentItem,string>();var seen=new HashSet<string>();
        foreach(var item in items)
        {
            var keys=PrintLedger.Keys(item.Path);var printed=Queue.Ledger.Find(keys);
            bool again=keys.Any(seen.Contains);seen.UnionWith(keys);
            if(printed!=null)repeats[item]=$"печатался {printed.Time:dd.MM.yyyy HH:mm}, {printed.Printer}";
            else if(again)repeats[item]="второй раз в этом списке";
        }
        return repeats;
    });
    public Func<IReadOnlyList<string>,int,RepeatChoice>? ConfirmRepeat {get;set;}
    public event Action<string>? ReportReady;
    public async Task Pause(){await Queue.PauseResume();Raise(nameof(PauseText));}
    public async Task Stop(){await Queue.Stop();Raise(nameof(PauseText));}
    public async Task Poll()
    {
        var states=await Queue.Poll();
        foreach(var d in Documents)if(states.TryGetValue(d.Id,out string? status)&&d.Submitted)d.Status=status;
    }
    public Task PreviewPageAsync(int page)=>PreviewAsync(page-1-PreviewIndex);
    public async Task PreviewAsync(int delta=0)
    {
        var item=Selected;int version=++_previewVersion;
        _previewCancel?.Cancel();
        Preview=null;PreviewCount=0;PreviewPaper="";PreviewText="Предпросмотр";
        PreviewLoading=false;PreviewHint="Выберите документ для просмотра";
        Raise(nameof(PreviewCount));Raise(nameof(PreviewPaper));RaisePreviewNavigation();
        if(item==null)return;
        if(Busy||Loading){PreviewHint="Просмотр будет доступен после завершения обработки";return;}
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _previewCancel=cancellation;var token=cancellation.Token;
        PreviewLoading=true;PreviewHint="Подготовка предпросмотра…";
        PreviewIndex=Math.Max(0,PreviewIndex+delta);
        int index=PreviewIndex;var app=Settings.Clone();
        bool acquired=false;
        try
        {
            await Task.Delay(120,token);
            await _prepare.WaitAsync(token);acquired=true;
            var settings=item.Effective(app.Print);
            string printer=string.IsNullOrEmpty(settings.Printer)?Printer:settings.Printer;
            var result=await Sta.Run(()=>
            {
                token.ThrowIfCancellationRequested();
                using var source=_factory.Open(item,settings,app,token);
                PrinterSetup? setup=null;
                try
                {
                    if(!string.IsNullOrWhiteSpace(printer))setup=PrinterService.Setup(printer,settings);
                    var size=setup?.Size??PrinterService.PaperSize(settings);
                    var printable=setup?.Printable??new Rect(new Point(),size);
                    // Cap only the preview copy; actual print settings are unchanged.
                    int dpi=Math.Max(12,Math.Min(200,(int)(96*Math.Sqrt(12_000_000/(size.Width*size.Height)))));
                    var viewSettings=settings.Clone();viewSettings.Dpi=Math.Min(settings.Dpi,dpi);
                    var paginator=new SheetPaginator(source,viewSettings,size,printable,item.Name,token);
                    if(paginator.PageCount==0)throw new InvalidOperationException("В выбранном диапазоне нет страниц.");
                    index=Math.Min(index,paginator.PageCount-1);
                    using var page=paginator.GetPage(index);
                    token.ThrowIfCancellationRequested();
                    var area=new Rect(Math.Max(printable.Left,settings.MarginLeft*96/25.4),Math.Max(printable.Top,settings.MarginTop*96/25.4),0,0);
                    area.Width=Math.Max(0,Math.Min(printable.Right,size.Width-settings.MarginRight*96/25.4)-area.X);
                    area.Height=Math.Max(0,Math.Min(printable.Bottom,size.Height-settings.MarginBottom*96/25.4)-area.Y);
                    return(Bitmap:SheetPaginator.Rasterize(page.Visual,size,dpi),Count:paginator.PageCount,Index:index,Size:size,Area:area);
                }finally{setup?.Dispose();}
            });
            if(version!=_previewVersion)return;
            PreviewWidth=result.Size.Width;PreviewHeight=result.Size.Height;PreviewArea=result.Area;
            PreviewPaper=$"{result.Size.Width*25.4/96:0.#} × {result.Size.Height*25.4/96:0.#} мм · "+(result.Size.Width>result.Size.Height?"Альбомная":"Книжная");
            PreviewCount=result.Count;PreviewIndex=result.Index;PreviewText=$"Сторона {result.Index+1} из {result.Count}";
            foreach(string name in new[]{nameof(PreviewWidth),nameof(PreviewHeight),nameof(PreviewArea),nameof(PreviewPaper),nameof(PreviewCount)})Raise(name);
            PreviewHint="";Preview=result.Bitmap;RaisePreviewNavigation();
        }
        catch(OperationCanceledException){if(version==_previewVersion)PreviewText="Просмотр приостановлен на время обработки";}
        catch(Exception e){if(version==_previewVersion){Preview=null;PreviewText=e.Message;}}
        finally
        {
            if(acquired)_prepare.Release();
            if(version==_previewVersion){PreviewLoading=false;if(Preview==null)PreviewHint=PreviewText;}
            if(ReferenceEquals(_previewCancel,cancellation))_previewCancel=null;
        }
    }
    public async Task ColorCount()
    {
        if(Busy||Loading)return;
        Loading=true;await _prepare.WaitAsync();
        try
        {
            foreach(var item in Documents.Where(d=>d.Included).ToArray())
            {
                var settings=item.Effective(Settings.Print);var app=Settings.Clone();
                try
                {
                    var count=await Sta.Run(()=>
                    {
                        using var source=_factory.Open(item,settings,app,_lifetime.Token);int color=0,gray=0;
                        foreach(int page in PageSelection.Parse(settings,source.Count))
                        {
                            var image=SheetPaginator.Rasterize(source.Render(page,72),source.PageSize(page),72);
                            var rgb=new FormatConvertedBitmap(image,System.Windows.Media.PixelFormats.Bgra32,null,0);
                            int stride=rgb.PixelWidth*4;var pixels=new byte[stride*rgb.PixelHeight];rgb.CopyPixels(pixels,stride,0);
                            bool found=false;for(int i=0;i<pixels.Length;i+=4)if(Math.Abs(pixels[i]-pixels[i+1])>12||Math.Abs(pixels[i+1]-pixels[i+2])>12){found=true;break;}
                            if(found)color++;else gray++;
                        }
                        return(color,gray);
                    });
                    Journal.Write(item.Name,$"Оценка цвета по растру 72 DPI: цветных {count.color}, ч/б {count.gray}. Без учёта штампов и настроек драйвера.");
                }catch(Exception e){Journal.Write(item.Name,e.Message);}
            }
            Info="Подсчёт цвета завершён, результат в журнале.";
        }
        finally{_prepare.Release();Loading=false;}
    }
    public void ToggleWatch()
    {
        if(_watch!=null){_watch.Dispose();_watch=null;Raise(nameof(WatchText));return;}
        if(!Directory.Exists(Settings.WatchFolder))throw new DirectoryNotFoundException("Укажите существующую папку в настройках программы.");
        _watch=new(Settings.WatchFolder,Settings.Recursive,async (path,watchToken)=>
        {
            await _watchSerial.WaitAsync(watchToken);
            try
            {
                bool handled=false;
                while(!handled)
                {
                    while(Busy||Loading)await Task.Delay(1000,watchToken);
                    handled=await _ui.InvokeAsync(async()=>
                    {
                        watchToken.ThrowIfCancellationRequested();
                        if(Busy||Loading)return false;
                        var ids=Documents.Select(d=>d.Id).ToHashSet();await Add([path]);
                        watchToken.ThrowIfCancellationRequested();
                        if(Settings.WatchPrint)
                        {
                            var added=Documents.Where(d=>!ids.Contains(d.Id)).ToArray();
                            if(added.Length>0)await Print(only:added);
                        }
                        return true;
                    }).Task.Unwrap();
                }
            }
            finally{_watchSerial.Release();}
        },msg=>Journal.Write("Папка",msg));
        Raise(nameof(WatchText));Info=Settings.WatchPrint?"Наблюдение включено: новые документы будут печататься автоматически.":"Наблюдение включено: новые документы добавляются в очередь.";
    }
    public void Save()
    {
        try{Store.Save(Settings);Store.Write(Path.Combine(Store.Root,"queue.json"),Documents.ToArray());}
        catch(Exception e){Error(e);}
    }
    public void Error(Exception e){Info=e.Message;Journal.Write("Ошибка",e.Message);}
    public void Dispose(){Save();_lifetime.Cancel();_watch?.Dispose();}
}
