using System.Collections.Concurrent;
using System.Printing;
using System.Windows.Xps.Packaging;
using GreenBatchPrint.DocumentHandlers;
using GreenBatchPrint.Infrastructure;
using GreenBatchPrint.Logging;
using GreenBatchPrint.Models;
using GreenBatchPrint.Settings;
namespace GreenBatchPrint.Printing;
public sealed record JobRecord(Guid ItemId,string Printer,int Id,string Name,DateTime Submitted,Guid[]? Others=null)
{
    public IEnumerable<Guid> Items()=>Others==null?[ItemId]:Others.Prepend(ItemId);
}
public sealed class QueueManager
{
    public static string CoverText(IEnumerable<DocumentItem> items,int repeat)=>$"Пачка от {DateTime.Now:g}\nПовтор {repeat+1}\n\n"+string.Join("\n",items.Select(x=>x.Name));
    private readonly DocumentFactory _factory=new();
    private readonly ManualResetEventSlim _resume=new(true);
    private CancellationTokenSource? _cancel;
    private string? _activeSubmissionKey;
    private sealed record Part(DocumentItem Item,IPageSource Source,PrintSettings Settings,SheetPaginator Pages,bool Service);
    // Documents collected for the next job; they share one printer setup.
    private readonly List<Part> _parts=[];
    private PrinterSetup? _setup;
    private string _printer="",_settingsKey="",_setupKey="";
    private bool _merge,_expandCopies;
    private List<string> _rows=[];
    private readonly ConcurrentDictionary<string,JobRecord> _jobs=new();
    private readonly ConcurrentDictionary<string,string> _pollErrors=new();
    private static string JobsPath=>Path.Combine(Store.Root,"spool-jobs.json");
    public QueueManager()
    {
        foreach(var job in Store.Read(JobsPath,new List<JobRecord>()))_jobs[job.Printer+"|"+job.Name]=job;
    }
    private void SaveJobs()
    {
        try{Store.Write(JobsPath,_jobs.Values.ToArray());}catch(Exception e){Journal.Write("Сохранение заданий",e.Message);}
    }
    public PrintLedger Ledger {get;}=new();
    public bool Running {get;private set;}
    public bool Paused {get;private set;}
    public event Action<DocumentItem,string,string>? Status;
    public event Action<int,int>? Progress;
    public IReadOnlyCollection<JobRecord> Jobs=>_jobs.Values.ToArray();
    public async Task Run(IReadOnlyList<DocumentItem> items,AppSettings app,string printer)
    {
        if(Running)throw new InvalidOperationException("Очередь уже выполняется.");
        app=app.Clone();app.Print.Validate();Running=true;Paused=false;_resume.Set();_cancel?.Dispose();_cancel=new();_activeSubmissionKey=null;
        _merge=app.MergeJobs;_expandCopies=_merge&&items.Count>1;
        var token=_cancel.Token;
        var rows=_rows=[];int done=0,total=items.Count*app.Print.BatchRepeat;
        string reportPrinter=string.IsNullOrWhiteSpace(app.Print.Printer)?printer:app.Print.Printer;
        try
        {
            await Sta.Run(()=>
            {
                for(int repeat=0;repeat<app.Print.BatchRepeat;repeat++)
                {
                    if(app.Print.Cover)ServiceSheet("Титульный лист",CoverText(items,repeat),app.Print,reportPrinter,token);
                    var folders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int position=0;
                    foreach(var item in items)
                    {
                        token.ThrowIfCancellationRequested();_resume.Wait(token);
                        var s=app.Print;
                        string target=printer;
                        try
                        {
                            s=item.Effective(app.Print);
                            target=string.IsNullOrWhiteSpace(s.Printer)?printer:s.Printer;
                            Status?.Invoke(item,"Подготовка","");
                            var source=_factory.Open(item,s,app,token);bool queued=false;
                            try
                            {
                            string folder=Path.GetDirectoryName(item.Path)??"";
                            if(s.FolderCovers&&folders.Add(folder))ServiceSheet("Папка",folder,s,target,token);
                            if(s.Separators&&position>0)ServiceSheet("Разделитель",item.Name,s,target,token);
                            Add(item,source,s,target,false,token);queued=true;
                            }
                            finally{if(!queued)source.Dispose();}
                            if(!_merge)Flush(token);
                        }
                        catch(OperationCanceledException){Status?.Invoke(item,"Отменено","");throw;}
                        catch(SpoolTransferException)
                        {
                            // Flush has already marked the documents of the failed job.
                            if(!item.Failed)Status?.Invoke(item,"Не отправлено","");
                            throw; // Do not retry, print an error sheet, or submit the rest of this batch.
                        }
                        catch(Exception e)
                        {
                            Status?.Invoke(item,"Ошибка",e.Message);Journal.Write(item.Name,e.Message);rows.Add($"{item.Name}\tОшибка: {e.Message}");
                            if(s.ErrorSheet)try{ServiceSheet("Не напечатано",item.Name+"\n\n"+e.Message,s,target,token);}catch(Exception nested){Journal.Write("Лист ошибки",nested.Message);}
                        }
                        position++;Progress?.Invoke(++done,total);
                    }
                    if(app.Print.EndSheet)ServiceSheet("Конец пачки",$"Конец пачки\n{DateTime.Now:g}",app.Print,reportPrinter,token);
                }
                if(app.PrintReport)Flush(token); // The report lists results, so the documents go first.
                if(app.PrintReport)ServiceSheet("Отчёт о передаче в Windows",string.Join("\n",rows),app.Print,reportPrinter,token);
                Flush(token);
                return true;
            });
        }
        catch(OperationCanceledException)
        {
            await Control("cancel");
            foreach(var item in items.Where(x=>!x.Submitted&&!x.Failed))Status?.Invoke(item,"Отменено","");
            Journal.Write("Очередь","Обработка оставшихся документов отменена.");
        }
        catch(SpoolTransferException)
        {
            if(_activeSubmissionKey!=null)await Control("cancel",_activeSubmissionKey);
            foreach(var item in items.Where(x=>!x.Submitted&&!x.Failed))Status?.Invoke(item,"Не отправлено","");
            throw;
        }
        finally
        {
            Discard();
            Running=false;Paused=false;_resume.Set();
            if(app.SaveReport)
            {
                try{string folder=string.IsNullOrWhiteSpace(app.ReportFolder)?Path.Combine(Store.Root,"Reports"):app.ReportFolder;Directory.CreateDirectory(folder);File.WriteAllLines(Path.Combine(folder,$"batch-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt"),rows.Prepend("Статус передачи в Windows, не подтверждение физической печати."));}
                catch(Exception e){Journal.Write("Отчёт",e.Message);}
            }
        }
    }
    private void ServiceSheet(string title,string body,PrintSettings settings,string printer,CancellationToken token)
    {
        var s=ServiceSettings(settings);var source=new TextSource(body,title);
        try{Add(new DocumentItem{Path=title},source,s,printer,true,token);}catch{source.Dispose();throw;}
        if(!_merge)Flush(token);
    }
    private static PrintSettings ServiceSettings(PrintSettings settings)
    {
        var s=settings.Clone();
        s.Range="";s.Subset=PageSubset.Все;s.Reverse=false;s.Booklet=false;s.PagesPerSheet=1;s.Copies=1;s.Duplex=DuplexMode.Нет;return s;
    }
    private void Add(DocumentItem item,IPageSource source,PrintSettings s,string printer,bool service,CancellationToken token)
    {
        var forDriver=s.Clone();if(_expandCopies)forDriver.Copies=1;
        string settingsKey=System.Text.Json.JsonSerializer.Serialize(forDriver);
        if(_setup==null||printer!=_printer||settingsKey!=_settingsKey)
        {
            var setup=PrinterService.Setup(printer,forDriver);bool used=false;
            try
            {
                string setupKey;
                using(var reader=new StreamReader(setup.Ticket.GetXmlStream()))setupKey=$"{setup.Size}|{setup.Printable}|{reader.ReadToEnd()}";
                foreach(var warning in setup.Warnings)Journal.Write(item.Name,warning);
                if(_setup==null||printer!=_printer||setupKey!=_setupKey)
                {
                    Flush(token);_setup=setup;_printer=printer;_setupKey=setupKey;used=true;
                }
                _settingsKey=settingsKey;
            }
            finally{if(!used)setup.Dispose();}
        }
        _parts.Add(new Part(item,source,s,Pages(item,source,s,token),service));
    }
    private SheetPaginator Pages(DocumentItem item,IPageSource source,PrintSettings s,CancellationToken token)
        =>new(source,s,_setup!.Size,_setup.Printable,item.Name,token,()=>_resume.Wait(token));
    private void Discard()
    {
        foreach(var part in _parts)try{part.Source.Dispose();}catch(Exception e){Journal.Write(part.Item.Name,e.Message);}
        _parts.Clear();_setup?.Dispose();_setup=null;
    }
    private void Fail(Part part,string message,string row)
    {
        Journal.Write(part.Item.Name,message);if(part.Service)return;
        Status?.Invoke(part.Item,"Ошибка",message);_rows.Add($"{part.Item.Name}\t{row}: {message}");
    }
    private void Flush(CancellationToken token)
    {
        if(_parts.Count==0){Discard();return;}
        var setup=_setup!;string printer=_printer;
        string path=Path.Combine(Store.Cache,Guid.NewGuid().ToString("N")+".xps");
        try
        {
            while(true)
            {
                var paginator=new BatchPaginator(_parts.Select(p=>(p.Pages,p.Settings)).ToArray(),setup.Size,setup.Printable,_expandCopies);
                try
                {
                    using(var xps=new XpsDocument(path,FileAccess.ReadWrite))
                        XpsDocument.CreateXpsDocumentWriter(xps).Write(paginator,setup.Ticket);
                    break;
                }
                catch(OperationCanceledException){throw;}
                catch(Exception e)
                {
                    // Nothing has been sent yet: leave out the document that cannot be drawn and rebuild the job.
                    token.ThrowIfCancellationRequested();File.Delete(path);
                    int index=paginator.CurrentPart;var bad=_parts[index];
                    Fail(bad,e.Message,"Ошибка");bad.Source.Dispose();_parts.RemoveAt(index);
                    if(!bad.Service&&bad.Settings.ErrorSheet)
                    {
                        var source=new TextSource(bad.Item.Name+"\n\n"+e.Message,"Не напечатано");var s=ServiceSettings(bad.Settings);s.Duplex=bad.Settings.Duplex;s.MarginLeft=s.MarginTop=s.MarginRight=s.MarginBottom=0;
                        var sheet=new DocumentItem{Path="Не напечатано"};_parts.Insert(index,new Part(sheet,source,s,Pages(sheet,source,s,token),true));
                    }
                    if(_parts.Count==0)return;
                }
            }
            var items=_parts.Where(p=>!p.Service).ToArray();var first=(items.FirstOrDefault()??_parts[0]).Item;
            string title=_parts.Count==1?first.Name:$"Пачка: документов {items.Length}";
            token.ThrowIfCancellationRequested();_resume.Wait(token);
            foreach(var part in items)Status?.Invoke(part.Item,"Передача в Windows","");
            string jobName="Тираж "+title+" "+Guid.NewGuid().ToString("N")[..8];
            string key=printer+"|"+jobName;
            _activeSubmissionKey=key;
            var others=items.Select(p=>p.Item.Id).Where(id=>id!=first.Id).Distinct().ToArray();
            var record=new JobRecord(first.Id,printer,0,jobName,DateTime.Now,others.Length==0?null:others);
            _jobs[key]=record;SaveJobs();
            Journal.Write(title,$"Подготовлен XPS ({new FileInfo(path).Length:N0} байт). Начало передачи в {printer}; имя задания: {jobName}.");
            SpoolState result;
            try
            {
                result=SpoolTransfer.Send(printer,jobName,path,setup.Ticket,token,()=>Paused,state=>
                {
                    if(state.JobId>0&&record.Id!=state.JobId)
                    {
                        record=record with{Id=state.JobId};_jobs[key]=record;SaveJobs();
                        Journal.Write(title,$"Windows присвоила номер задания {state.JobId}.");
                        if(Paused)Control("pause",key).GetAwaiter().GetResult();
                    }
                    if(state.Pages>0)Status?.Invoke(first,$"Передача в Windows: {state.Pages}","");
                });
            }
            catch(OperationCanceledException){throw;}
            catch(Exception e)
            {
                var error=e as SpoolTransferException??new SpoolTransferException("Не завершена передача в Windows: "+e.Message);
                foreach(var part in items)Fail(part,error.Message,"Ошибка передачи");
                throw error;
            }
            foreach(var part in items)
            {
                Status?.Invoke(part.Item,"Передано в Windows","");_rows.Add($"{part.Item.Name}\tПередано в Windows");
                try{Journal.History(new {Time=DateTime.Now,File=part.Item.Path,Printer=printer,JobId=result.JobId,Status="Передано в Windows",Settings=part.Settings});}
                catch(Exception e){Journal.Write("История",e.Message);}
                try{Ledger.Record(part.Item.Path,printer);}catch(Exception e){Journal.Write("Журнал напечатанного",e.Message);}
            }
            Journal.Write(title,$"Передача завершена, задание {(result.JobId>0?result.JobId.ToString():"номер не получен")}, принтер {printer}.");
            token.ThrowIfCancellationRequested();
            if(Paused)Control("pause",key).GetAwaiter().GetResult();
            _activeSubmissionKey=null;
        }
        finally{Discard();try{File.Delete(path);}catch{}}
    }
    public async Task PauseResume()
    {
        Paused=!Paused;if(Paused)_resume.Reset();else _resume.Set();
        await Control(Paused?"pause":"resume");
    }
    public async Task Stop()
    {
        _cancel?.Cancel();_resume.Set();Paused=false;await Control("cancel");
    }
    private async Task<bool> Control(string action,string? onlyKey=null)
    {
        // A network queue or stalled driver must not block Stop/Close indefinitely.
        try{return await ControlCore(action,onlyKey).WaitAsync(TimeSpan.FromSeconds(5));}
        catch(TimeoutException)
        {
            Journal.Write("Управление заданием","Windows не ответила за 5 секунд. Проверьте состояние задания в очереди принтера.");
            return false;
        }
    }
    private Task<bool> ControlCore(string action,string? onlyKey)=>Sta.Run(()=>
    {
        foreach(var pair in _jobs.ToArray().Where(x=>onlyKey==null||x.Key==onlyKey))
        {
            try
            {
                using var queue=PrinterService.Open(pair.Value.Printer);
                using var collection=queue.GetPrintJobInfoCollection();
                var job=collection.FirstOrDefault(x=>x.Name==pair.Value.Name&&(pair.Value.Id==0||x.JobIdentifier==pair.Value.Id));
                if(job==null)continue;
                // Job IDs may be reused after spooler restart. Never touch another application's job.
                if(job.Name!=pair.Value.Name){_jobs.TryRemove(pair.Key,out _);continue;}
                if(action=="pause")job.Pause();else if(action=="resume")job.Resume();else job.Cancel();
            }catch(Exception e){Journal.Write("Управление заданием",e.Message);}
        }
        SaveJobs();
        return true;
    });
    public Task<Dictionary<Guid,string>> Poll()=>Sta.Run(()=>
    {
        int previousCount=_jobs.Count;
        var states=new Dictionary<Guid,string>();
        foreach(var pair in _jobs.ToArray())
        {
            var r=pair.Value;void Set(string state){foreach(var id in r.Items())states[id]=state;}
            try
            {
                using var queue=PrinterService.Open(r.Printer);
                using var collection=queue.GetPrintJobInfoCollection();
                var job=collection.FirstOrDefault(x=>(r.Id==0||x.JobIdentifier==r.Id)&&x.Name==r.Name);
                if(job==null)
                {
                    if(r.Id==0&&Running)continue;
                    Set("Убрано из очереди Windows; результат не подтверждён");_jobs.TryRemove(pair.Key,out _);continue;
                }
                if(r.Id==0){_jobs[pair.Key]=r with{Id=job.JobIdentifier};SaveJobs();}
                _pollErrors.TryRemove(pair.Key,out _);
                job.Refresh();
                if(job.IsPrinted||job.IsCompleted){Set("Завершено по данным Windows");_jobs.TryRemove(pair.Key,out _);}
                else if(job.IsDeleted||job.IsDeleting){Set("Удалено из очереди Windows");_jobs.TryRemove(pair.Key,out _);}
                else if(job.IsInError||job.IsOffline||job.IsPaperOut||job.IsBlocked)Set("Windows: "+job.JobStatus);
                else if(job.IsPaused)Set("Приостановлено в Windows");
                else if(job.IsPrinting)Set("Windows: выполняется печать");
                else Set("В очереди Windows");
            }
            catch(Exception e)
            {
                if(!_pollErrors.TryGetValue(pair.Key,out var previous)||previous!=e.Message){Journal.Write("Статус Windows",e.Message);_pollErrors[pair.Key]=e.Message;}
                Set("Статус Windows недоступен");
            }
        }
        if(_jobs.Count!=previousCount)SaveJobs();
        return states;
    });
}
