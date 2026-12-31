using System.Printing;
using System.Windows;
using System.Text;
using GreenBatchPrint.Models;
namespace GreenBatchPrint.Printing;
public sealed record PrinterSetup(PrintQueue Queue,PrintTicket Ticket,Size Size,Rect Printable,List<string> Warnings) : IDisposable
{public void Dispose()=>Queue.Dispose();}
public static class PrinterService
{
    public static Size PaperSize(PrintSettings s)
    {
        (double w,double h)=s.Paper switch
        {
            PaperKind.A3=>(297,420),PaperKind.A5=>(148,210),PaperKind.Letter=>(215.9,279.4),
            PaperKind.Legal=>(215.9,355.6),PaperKind.Свой=>(s.WidthMm,s.HeightMm),_=>(210,297)
        };
        if(s.Orientation==Models.PageOrientation.Альбомная||s.Booklet)(w,h)=(h,w);
        return new Size(w*96/25.4,h*96/25.4);
    }
    public static (string[] Names,string Default) List()
    {
        using var server=new LocalPrintServer();
        using var queues=server.GetPrintQueues(new[]{EnumeratedPrintQueueTypes.Local,EnumeratedPrintQueueTypes.Connections});
        string def="";try{using var q=LocalPrintServer.GetDefaultPrintQueue();def=q.FullName;}catch{}
        return(queues.Select(q=>q.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray(),def);
    }
    public static PrintQueue Open(string name)
    {
        if(string.IsNullOrWhiteSpace(name))throw new InvalidOperationException("Выберите принтер.");
        if(name.StartsWith(@"\\"))
        {
            int split=name.LastIndexOf('\\');
            return new PrintQueue(new PrintServer(name[..split]),name[(split+1)..]);
        }
        return new PrintQueue(new LocalPrintServer(),name);
    }
    public static string Capabilities(string name)
    {
        using var q=Open(name);var c=q.GetPrintCapabilities();
        return $"{name}\nСостояние: {q.QueueStatus}\nЦвет: {string.Join(", ",c.OutputColorCapability)}\nДуплекс: {string.Join(", ",c.DuplexingCapability)}\nБумага: {string.Join(", ",c.PageMediaSizeCapability.Select(x=>x.PageMediaSizeName))}\nЛотки: {string.Join(", ",c.InputBinCapability)}\nМаксимум копий по драйверу: {c.MaxCopyCount}";
    }
    public static PrinterSetup Setup(string name,PrintSettings s)
    {
        var q=Open(name);try
        {
            var ticket=q.UserPrintTicket??q.DefaultPrintTicket;
            if(!string.IsNullOrEmpty(s.DriverTicketXml))
            {
                using var stream=new MemoryStream(Encoding.UTF8.GetBytes(s.DriverTicketXml));ticket=new PrintTicket(stream);
            }
            ticket=ticket.Clone();var caps=q.GetPrintCapabilities(ticket);var warnings=new List<string>();
            ticket.CopyCount=s.Copies;ticket.Collation=s.Collate?Collation.Collated:Collation.Uncollated;
            var duplex=s.Duplex switch{DuplexMode.ДлиннаяСторона=>Duplexing.TwoSidedLongEdge,DuplexMode.КороткаяСторона=>Duplexing.TwoSidedShortEdge,_=>Duplexing.OneSided};
            if(s.Duplex!=DuplexMode.Нет&&!caps.DuplexingCapability.Contains(duplex))throw new InvalidOperationException("Драйвер не поддерживает выбранную двустороннюю печать.");
            ticket.Duplexing=duplex;
            if(s.Color==ColorMode.Цветная)
            {
                if(!caps.OutputColorCapability.Contains(OutputColor.Color))throw new InvalidOperationException("Драйвер не поддерживает цветную печать.");
                ticket.OutputColor=OutputColor.Color;
            }
            if(s.Color==ColorMode.ЧерноБелая)
                ticket.OutputColor=caps.OutputColorCapability.Contains(OutputColor.Grayscale)?OutputColor.Grayscale:OutputColor.Monochrome;
            ticket.PageOrientation=s.Orientation==Models.PageOrientation.Альбомная||s.Booklet?System.Printing.PageOrientation.Landscape:System.Printing.PageOrientation.Portrait;
            PageMediaSizeName? media=s.Paper switch{PaperKind.A4=>PageMediaSizeName.ISOA4,PaperKind.A3=>PageMediaSizeName.ISOA3,PaperKind.A5=>PageMediaSizeName.ISOA5,PaperKind.Letter=>PageMediaSizeName.NorthAmericaLetter,PaperKind.Legal=>PageMediaSizeName.NorthAmericaLegal,_=>null};
            if(media.HasValue)
            {
                if(!caps.PageMediaSizeCapability.Any(p=>p.PageMediaSizeName==media))throw new InvalidOperationException("Принтер не поддерживает выбранный размер бумаги.");
                ticket.PageMediaSize=new PageMediaSize(media.Value);
            }
            else if(s.Paper==PaperKind.Свой)ticket.PageMediaSize=new PageMediaSize(s.WidthMm*96/25.4,s.HeightMm*96/25.4);
            if(!string.IsNullOrWhiteSpace(s.Tray))
            {
                if(!Enum.TryParse<InputBin>(s.Tray,true,out var tray))throw new ArgumentException("Неверный лоток. Скопируйте название из возможностей принтера.");
                if(caps.InputBinCapability.Contains(tray))ticket.InputBin=tray;
                else throw new InvalidOperationException("Выбранный лоток отсутствует у принтера.");
            }
            // N-up and scale are applied by our paginator, never a second time by the driver.
            ticket.PagesPerSheet=1;ticket.PageScalingFactor=100;
            var result=q.MergeAndValidatePrintTicket(q.DefaultPrintTicket,ticket);
            if(result.ConflictStatus==ConflictStatus.ConflictResolved)warnings.Add("Драйвер скорректировал конфликтующие параметры.");
            var valid=result.ValidatedPrintTicket;
            if(valid.Duplexing!=duplex && s.Duplex!=DuplexMode.Нет)throw new InvalidOperationException("Драйвер отклонил дуплекс.");
            if(valid.CopyCount.HasValue&&valid.CopyCount!=s.Copies)throw new InvalidOperationException("Драйвер отклонил число копий.");
            if(media.HasValue&&valid.PageMediaSize?.PageMediaSizeName!=media)throw new InvalidOperationException("Драйвер отклонил размер бумаги.");
            if(s.Paper==PaperKind.Свой && (Math.Abs((valid.PageMediaSize?.Width??0)-s.WidthMm*96/25.4)>1||Math.Abs((valid.PageMediaSize?.Height??0)-s.HeightMm*96/25.4)>1))
                throw new InvalidOperationException("Драйвер отклонил пользовательский размер бумаги.");
            if(!string.IsNullOrWhiteSpace(s.Tray)&&valid.InputBin!=ticket.InputBin)throw new InvalidOperationException("Драйвер отклонил выбранный лоток.");
            if(s.Color==ColorMode.Цветная&&valid.OutputColor!=OutputColor.Color)throw new InvalidOperationException("Драйвер отклонил цветной режим.");
            if(valid.PageOrientation!=ticket.PageOrientation)throw new InvalidOperationException("Драйвер отклонил ориентацию страницы.");
            if(s.FeedY!=0)
            {
                // Label printers creep when the page is longer or shorter than the real label pitch.
                var media0=valid.PageMediaSize;
                if(media0?.Width is not double mediaWidth||media0.Height is not double mediaHeight)throw new InvalidOperationException("Поправка подачи: драйвер не сообщил размер листа.");
                double wanted=mediaHeight+s.FeedY*96/25.4;
                var corrected=valid.Clone();corrected.PageMediaSize=new PageMediaSize(mediaWidth,wanted);
                valid=q.MergeAndValidatePrintTicket(q.DefaultPrintTicket,corrected).ValidatedPrintTicket;
                if(Math.Abs((valid.PageMediaSize?.Height??0)-wanted)>0.2||Math.Abs((valid.PageMediaSize?.Width??0)-mediaWidth)>0.2)
                    throw new InvalidOperationException("Этот принтер не поддерживает поправку подачи. Укажите 0.");
            }
            caps=q.GetPrintCapabilities(valid);
            double w=valid.PageMediaSize?.Width??793.7,h=valid.PageMediaSize?.Height??1122.5;
            bool landscape=valid.PageOrientation is System.Printing.PageOrientation.Landscape or System.Printing.PageOrientation.ReverseLandscape;
            if(landscape&&w<h)(w,h)=(h,w);
            if(!landscape&&w>h)(w,h)=(h,w);
            var area=caps.PageImageableArea;
            Rect printable=area==null?new Rect(0,0,w,h):new Rect(area.OriginWidth,area.OriginHeight,area.ExtentWidth,area.ExtentHeight);
            printable.Intersect(new Rect(0,0,w,h));
            return new(q,valid,new Size(w,h),printable,warnings);
        }catch{q.Dispose();throw;}
    }
}
