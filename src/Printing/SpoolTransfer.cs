using System.Diagnostics;
using System.Printing;
using System.Text.Json;
using System.Windows.Threading;
using System.Windows.Xps;
using System.Windows.Xps.Packaging;
using GreenBatchPrint.Settings;

namespace GreenBatchPrint.Printing;

internal sealed record SpoolRequest(string Printer,string JobName,string XpsPath,string TicketXml);
internal sealed record SpoolState(int JobId=0,int Pages=0,bool Complete=false,bool Cancelled=false,string Error="");
internal sealed class SpoolTransferException(string message) : Exception(message);

// The driver runs in our own child process. A blocked native call cannot keep the
// main application busy forever, or submit a document later after an apparent cancel.
internal static class SpoolTransfer
{
    internal static void WriteState(string path,SpoolState state)
    {
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(state));
        File.Move(path+".tmp",path,true);
    }
    private static SpoolState? ReadState(string path)
    {
        try{return JsonSerializer.Deserialize<SpoolState>(File.ReadAllText(path));}
        catch(IOException){return null;}
        catch(JsonException){return null;}
    }
    public static SpoolState Send(string printer,string name,string xps,PrintTicket ticket,
        CancellationToken token,Func<bool> paused,Action<SpoolState> progress)
    {
        string requestPath=Path.Combine(Store.Cache,Guid.NewGuid().ToString("N")+".print.json");
        string statePath=requestPath+".state",cancelPath=requestPath+".cancel";
        using(var xml=ticket.GetXmlStream())
        using(var reader=new StreamReader(xml))
            File.WriteAllText(requestPath,JsonSerializer.Serialize(new SpoolRequest(printer,name,xps,reader.ReadToEnd())));
        var start=new ProcessStartInfo(Environment.ProcessPath??throw new InvalidOperationException("Не найден EXE программы."))
        {UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        start.ArgumentList.Add("--print-worker");start.ArgumentList.Add(requestPath);
        Process? process=null;
        try
        {
            token.ThrowIfCancellationRequested();
            process=Process.Start(start)??throw new InvalidOperationException("Не удалось запустить передачу печати.");
            var activity=Stopwatch.StartNew();var cancelling=new Stopwatch();
            SpoolState? last=null;bool timedOut=false;
            while(!process.WaitForExit(150))
            {
                var state=ReadState(statePath);
                if(state!=null&&state!=last){last=state;activity.Restart();progress(state);}
                if(paused())activity.Restart();
                if(!cancelling.IsRunning&&(token.IsCancellationRequested||activity.Elapsed>TimeSpan.FromMinutes(3)))
                {
                    timedOut=!token.IsCancellationRequested;
                    File.WriteAllText(cancelPath,"");cancelling.Start();
                }
                if(cancelling.Elapsed>TimeSpan.FromSeconds(5))
                {
                    // Only the exact process created above; never kill a spooler or another app.
                    process.Kill(entireProcessTree:true);
                    if(!process.WaitForExit(5000))throw new SpoolTransferException("Не удалось остановить служебную передачу. Пачка остановлена; проверьте очередь принтера перед повтором.");
                    break;
                }
            }
            var final=ReadState(statePath)??last;
            if(final!=null)progress(final);
            token.ThrowIfCancellationRequested();
            if(timedOut)throw new SpoolTransferException("Драйвер не сообщил о продвижении передачи за 3 минуты. Пачка остановлена. Проверьте очередь принтера перед повторной печатью.");
            if(final?.Cancelled==true)throw new SpoolTransferException("Передача отменена драйвером. Пачка остановлена.");
            if(process.ExitCode!=0||final?.Complete!=true)
                throw new SpoolTransferException(final?.Error is {Length:>0} error?error:$"Служебная передача завершилась без подтверждения (код выхода 0x{process.ExitCode:X8}). Проверьте очередь принтера перед повторной печатью.");
            return final;
        }
        finally
        {
            // Exceptions while reading/writing IPC must not leave an unmonitored printer process.
            if(process!=null)
            {
                if(!process.HasExited){process.Kill(entireProcessTree:true);process.WaitForExit(5000);}
                process.Dispose();
            }
            foreach(string path in new[]{requestPath,statePath,statePath+".tmp",cancelPath})try{File.Delete(path);}catch(IOException){}
        }
    }
}

// Runs on the child application's STA dispatcher, without MainWindow or the tray.
// Write the existing FixedDocumentSequence, not its DocumentPaginator: the paginator
// serializer opens its own page scope and cannot nest the existing FixedPage in it.
// The dispatcher stays alive for asynchronous XPS serialization callbacks.
internal sealed class PrintWorker
{
    private readonly string _requestPath;
    private readonly DispatcherTimer _timer=new(){Interval=TimeSpan.FromMilliseconds(400)};
    private SpoolState _state=new();
    private SpoolRequest? _request;
    private PrintQueue? _queue;
    private XpsDocument? _document;
    private XpsDocumentWriter? _writer;
    private bool _finished,_cancelRequested;
    public PrintWorker(string requestPath)=>_requestPath=requestPath;
    public void Start()
    {
        try
        {
            _request=JsonSerializer.Deserialize<SpoolRequest>(File.ReadAllText(_requestPath))??throw new InvalidDataException("Не прочитано задание печати.");
            _queue=PrinterService.Open(_request.Printer);
            _queue.CurrentJobSettings.Description=_request.JobName;
            using var xml=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(_request.TicketXml));
            var ticket=new PrintTicket(xml);
            _document=new XpsDocument(_request.XpsPath,FileAccess.Read);
            var sequence=_document.GetFixedDocumentSequence()??throw new InvalidDataException("Не прочитан подготовленный XPS.");
            _writer=PrintQueue.CreateXpsDocumentWriter(_queue);
            _writer.WritingProgressChanged+=(_,e)=>
            {
                if(_finished)return;
                _state=_state with{Pages=Math.Max(_state.Pages,e.Number)};
                Save();
            };
            _writer.WritingCompleted+=(_,e)=>Finish(e.Error,e.Cancelled||_cancelRequested);
            _writer.WritingCancelled+=(_,_)=>Finish(null,true);
            _timer.Tick+=(_,_)=>
            {
                // Monitoring can temporarily fail even while the driver is accepting pages.
                // The parent also tracks the unique name, so no guessed ID is needed.
                try{DiscoverJob();}catch{}
                try
                {
                    if(!_cancelRequested&&File.Exists(_requestPath+".cancel"))
                    {_cancelRequested=true;_writer.CancelAsync();}
                }
                catch(Exception e){Finish(e,false);}
            };
            Save();_timer.Start();
            // Deferring the write also ensures Application.Startup has returned.
            Application.Current.Dispatcher.BeginInvoke(new Action(()=>
            {
                try
                {
                    if(File.Exists(_requestPath+".cancel")){Finish(null,true);return;}
                    _writer.WriteAsync(sequence,ticket);
                }
                catch(Exception e){Finish(e,false);}
            }));
        }
        catch(Exception e){Finish(e,false);}
    }
    public void Fail(Exception error)=>Finish(error,false);
    private void DiscoverJob()
    {
        if(_state.JobId!=0||_queue==null||_request==null)return;
        using var jobs=_queue.GetPrintJobInfoCollection();
        var job=jobs.FirstOrDefault(j=>j.Name==_request.JobName);
        if(job!=null){_state=_state with{JobId=job.JobIdentifier};Save();}
    }
    private void Save()=>SpoolTransfer.WriteState(_requestPath+".state",_state);
    private void Finish(Exception? error,bool cancelled)
    {
        if(_finished)return;_finished=true;_timer.Stop();
        try
        {
            try{DiscoverJob();}catch{}
            _state=_state with{Complete=error==null&&!cancelled,Cancelled=cancelled,Error=error?.ToString()??""};
            Save();
        }
        finally
        {
            // Shutdown ends the worker dispatcher; the parent owns cancellation of
            // any matching Windows job on error, including a job with an unknown ID.
            Application.Current.Shutdown(error==null&&!cancelled?0:1);
        }
    }
}
