using System.Windows;
using GreenBatchPrint.Logging;
namespace GreenBatchPrint;
public partial class App : Application
{
    private Mutex? _instance;
    protected override void OnStartup(StartupEventArgs e)
    {
        if(e.Args.Length==2&&e.Args[0]=="--print-worker")
        {
            // WPF rejects assigning null to StartupUri. Leave it unset for the
            // worker; only the interactive branch below specifies a window.
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            var worker=new Printing.PrintWorker(e.Args[1]);
            DispatcherUnhandledException+=(_,args)=>{args.Handled=true;worker.Fail(args.Exception);};
            base.OnStartup(e);worker.Start();return;
        }
        _instance=new Mutex(true,@"Local\GreenBatchPrint",out bool first);
        if(!first){MessageBox.Show("GreenBatch Print уже запущен. Откройте его через значок в области уведомлений.","GreenBatch Print");Shutdown();return;}
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        DispatcherUnhandledException+=(_,args)=>{Journal.Write("Необработанная ошибка",args.Exception.ToString());MessageBox.Show(args.Exception.Message,"GreenBatch Print");args.Handled=true;};
        StartupUri=new Uri("MainWindow.xaml",UriKind.Relative);
        base.OnStartup(e);
    }
    protected override void OnExit(ExitEventArgs e){try{_instance?.ReleaseMutex();}catch{} _instance?.Dispose();base.OnExit(e);}
}
