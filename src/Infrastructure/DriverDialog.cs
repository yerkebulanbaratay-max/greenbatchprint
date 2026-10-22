using System.Printing;
using System.Printing.Interop;
using System.Runtime.InteropServices;
using System.Text;
namespace GreenBatchPrint.Infrastructure;
public static class DriverDialog
{
    [DllImport("winspool.drv",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool OpenPrinter(string name,out IntPtr handle,IntPtr defaults);
    [DllImport("winspool.drv",SetLastError=true)]private static extern bool ClosePrinter(IntPtr handle);
    [DllImport("winspool.drv",CharSet=CharSet.Unicode)]private static extern int DocumentProperties(IntPtr window,IntPtr printer,string name,IntPtr output,IntPtr input,int mode);
    public static string? Show(IntPtr owner,string name,PrintTicket current)
    {
        if(!OpenPrinter(name,out var handle,IntPtr.Zero))throw new InvalidOperationException("Не удалось открыть свойства принтера.");
        IntPtr input=IntPtr.Zero,output=IntPtr.Zero;
        try
        {
            using var converter=new PrintTicketConverter(name,1);
            var data=converter.ConvertPrintTicketToDevMode(current,BaseDevModeType.UserDefault);
            int size=DocumentProperties(owner,handle,name,IntPtr.Zero,IntPtr.Zero,0);
            if(size<=0)throw new InvalidOperationException("Драйвер не предоставил свойства.");
            input=Marshal.AllocHGlobal(Math.Max(size,data.Length));output=Marshal.AllocHGlobal(size);
            Marshal.Copy(data,0,input,data.Length);
            if(DocumentProperties(owner,handle,name,output,input,14)!=1)return null;
            var devmode=new byte[size];Marshal.Copy(output,devmode,0,size);
            var ticket=converter.ConvertDevModeToPrintTicket(devmode);
            using var stream=ticket.GetXmlStream();using var reader=new StreamReader(stream,Encoding.UTF8);return reader.ReadToEnd();
        }
        finally{if(input!=IntPtr.Zero)Marshal.FreeHGlobal(input);if(output!=IntPtr.Zero)Marshal.FreeHGlobal(output);ClosePrinter(handle);}
    }
}
