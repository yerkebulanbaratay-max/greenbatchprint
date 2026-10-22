using System.Collections.Concurrent;
namespace GreenBatchPrint.Services;
public sealed class FolderMonitor : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly ConcurrentDictionary<string,byte> _pending=new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _stop=new();
    private readonly Func<string,CancellationToken,Task> _ready;
    public FolderMonitor(string path,bool recursive,Func<string,CancellationToken,Task> ready,Action<string> error)
    {
        _ready=ready;
        _watcher=new(path){IncludeSubdirectories=recursive,NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite|NotifyFilters.Size,InternalBufferSize=65536};
        _watcher.Created+=(_,e)=>Schedule(e.FullPath);
        _watcher.Renamed+=(_,e)=>Schedule(e.FullPath);
        _watcher.Error+=(_,e)=>error("Наблюдение: "+e.GetException().Message);
        _watcher.EnableRaisingEvents=true;
        void Schedule(string file)
        {
            if(!DocumentHandlers.DocumentFactory.Extensions.Contains(Path.GetExtension(file))||!_pending.TryAdd(file,0))return;
            _=Task.Run(async()=>
            {
                try
                {
                    long last=-1;int stable=0;
                    for(int i=0;i<120;i++)
                    {
                        await Task.Delay(1000,_stop.Token);
                        try
                        {
                            using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.None);
                            stable=stream.Length==last?stable+1:0;last=stream.Length;
                        }catch(IOException){stable=0;continue;}
                        if(stable>=2){await _ready(file,_stop.Token);return;}
                    }
                    error("Файл не готов за 2 минуты: "+file);
                }
                catch(OperationCanceledException){}
                catch(Exception e){error("Наблюдение: "+e.Message);}
                finally{_pending.TryRemove(file,out _);}
            });
        }
    }
    public void Dispose(){_stop.Cancel();_watcher.Dispose();}
}
