namespace GreenBatchPrint.Infrastructure;
public static class Sta
{
    public static Task<T> Run<T>(Func<T> action)
    {
        var tcs=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{try{tcs.SetResult(action());}catch(OperationCanceledException){tcs.SetCanceled();}catch(Exception e){tcs.SetException(e);}});
        thread.SetApartmentState(ApartmentState.STA);thread.IsBackground=true;thread.Start();return tcs.Task;
    }
}
