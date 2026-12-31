using System.Collections.Concurrent;
using System.Printing;
using System.Windows.Xps.Packaging;
using GreenBatchPrint.DocumentHandlers;
using GreenBatchPrint.Infrastructure;
using GreenBatchPrint.Logging;
using GreenBatchPrint.Models;
using GreenBatchPrint.Settings;
namespace GreenBatchPrint.Printing;
public sealed record JobRecord(Guid ItemId,string Printer,int Id,string Name,DateTime Submitted);
public sealed class QueueManager
{
    public static string CoverText(IEnumerable<DocumentItem> items,int repeat)=>$"Пачка от {DateTime.Now:g}\nПовтор {repeat+1}\n\n"+string.Join("\n",items.Select(x=>x.Name));
    private readonly DocumentFactory _factory=new();
    private readonly ManualResetEventSlim _resume=new(true);
    private CancellationTokenSource? _cancel;
    private string? _activeSubmissionKey;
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
        var token=_cancel.Token;
        var rows=new List<string>();int done=0,total=items.Count*app.Print.BatchRepeat;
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
                            using var source=_factory.Open(item,s,app,token);
                            string folder=Path.GetDirectoryName(item.Path)??"";
                            if(s.FolderCovers&&folders.Add(folder))ServiceSheet("Папка",folder,s,target,token);
                            if(s.Separators&&position>0)ServiceSheet("Разделитель",item.Name,s,target,token);
                            Submit(item,source,s,target,token);
                            try{Ledger.Record(item.Path,target);}catch(Exception e){Journal.Write("Журнал напечатанного",e.Message);}
                            rows.Add($"{item.Name}\tПередано в Windows");
                        }
                        catch(OperationCanceledException){Status?.Invoke(item,"Отменено","");throw;}
                        catch(SpoolTransferException e)
                        {
                            Status?.Invoke(item,"Ошибка",e.Message);Journal.Write(item.Name,e.Message);rows.Add($"{item.Name}\tОшибка передачи: {e.Message}");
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
                if(app.PrintReport)ServiceSheet("Отчёт о передаче в Windows",string.Join("\n",rows),app.Print,reportPrinter,token);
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
        using var source=new TextSource(body,title);var s=settings.Clone();
        s.Range="";s.Subset=PageSubset.Все;s.Reverse=false;s.Booklet=false;s.PagesPerSheet=1;s.Copies=1;s.Duplex=DuplexMode.Нет;
        Submit(new DocumentItem{Path=title},source,s,printer,token);
    }
    private void Submit(DocumentItem item,IPageSource source,PrintSettings s,string printer,CancellationToken token)
    {
        using var setup=PrinterService.Setup(printer,s);
        foreach(var warning in setup.Warnings)Journal.Write(item.Name,warning);
        string path=Path.Combine(Store.Cache,Guid.NewGuid().ToString("N")+".xps");
        try
        {
            using(var xps=new XpsDocument(path,FileAccess.ReadWrite))
            {
                var writer=XpsDocument.CreateXpsDocumentWriter(xps);
                var paginator=new SheetPaginator(source,s,setup.Size,setup.Printable,item.Name,token,()=>_resume.Wait(token));
                writer.Write(paginator,setup.Ticket);
            }
            token.ThrowIfCancellationRequested();_resume.Wait(token);Status?.Invoke(item,"Передача в Windows","");
            string jobName="GreenBatch "+item.Name+" "+Guid.NewGuid().ToString("N")[..8];
            string key=printer+"|"+jobName;
            _activeSubmissionKey=key;
            var record=new JobRecord(item.Id,printer,0,jobName,DateTime.Now);
            _jobs[key]=record;SaveJobs();
            Journal.Write(item.Name,$"Подготовлен XPS ({new FileInfo(path).Length:N0} байт). Начало передачи в {printer}; имя задания: {jobName}.");
            SpoolState result;
            try
            {
                result=SpoolTransfer.Send(printer,jobName,path,setup.Ticket,token,()=>Paused,state=>
                {
                    if(state.JobId>0&&record.Id!=state.JobId)
                    {
                        record=record with{Id=state.JobId};_jobs[key]=record;SaveJobs();
                        Journal.Write(item.Name,$"Windows присвоила номер задания {state.JobId}.");
                        if(Paused)Control("pause",key).GetAwaiter().GetResult();
                    }
                    if(state.Pages>0)Status?.Invoke(item,$"Передача в Windows: {state.Pages}","");
                });
            }
            catch(OperationCanceledException){throw;}
            catch(SpoolTransferException){throw;}
            catch(Exception e){throw new SpoolTransferException("Не завершена передача в Windows: "+e.Message);}
            Status?.Invoke(item,"Передано в Windows","");
            try{Journal.History(new {Time=DateTime.Now,File=item.Path,Printer=printer,JobId=result.JobId,Status="Передано в Windows",Settings=s});}
            catch(Exception e){Journal.Write("История",e.Message);}
            Journal.Write(item.Name,$"Передача завершена, задание {(result.JobId>0?result.JobId.ToString():"номер не получен")}, принтер {printer}.");
            token.ThrowIfCancellationRequested();
            if(Paused)Control("pause",key).GetAwaiter().GetResult();
            _activeSubmissionKey=null;
        }
        finally{try{File.Delete(path);}catch{}}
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
            var r=pair.Value;
            try
            {
                using var queue=PrinterService.Open(r.Printer);
                using var collection=queue.GetPrintJobInfoCollection();
                var job=collection.FirstOrDefault(x=>(r.Id==0||x.JobIdentifier==r.Id)&&x.Name==r.Name);
                if(job==null)
                {
                    if(r.Id==0&&Running)continue;
                    states[r.ItemId]="Убрано из очереди Windows; результат не подтверждён";_jobs.TryRemove(pair.Key,out _);continue;
                }
                if(r.Id==0){_jobs[pair.Key]=r with{Id=job.JobIdentifier};SaveJobs();}
                _pollErrors.TryRemove(pair.Key,out _);
                job.Refresh();
                if(job.IsPrinted||job.IsCompleted){states[r.ItemId]="Завершено по данным Windows";_jobs.TryRemove(pair.Key,out _);}
                else if(job.IsDeleted||job.IsDeleting){states[r.ItemId]="Удалено из очереди Windows";_jobs.TryRemove(pair.Key,out _);}
                else if(job.IsInError||job.IsOffline||job.IsPaperOut||job.IsBlocked)states[r.ItemId]="Windows: "+job.JobStatus;
                else if(job.IsPaused)states[r.ItemId]="Приостановлено в Windows";
                else if(job.IsPrinting)states[r.ItemId]="Windows: выполняется печать";
                else states[r.ItemId]="В очереди Windows";
            }
            catch(Exception e)
            {
                if(!_pollErrors.TryGetValue(pair.Key,out var previous)||previous!=e.Message){Journal.Write("Статус Windows",e.Message);_pollErrors[pair.Key]=e.Message;}
                states[r.ItemId]="Статус Windows недоступен";
            }
        }
        if(_jobs.Count!=previousCount)SaveJobs();
        return states;
    });
}
