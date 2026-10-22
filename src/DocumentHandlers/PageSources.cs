using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Xps.Packaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.Data.Pdf;
using System.Runtime.InteropServices.WindowsRuntime;

namespace GreenBatchPrint.DocumentHandlers;
public interface IPageSource : IDisposable
{
    int Count {get;}
    Size PageSize(int index);
    DrawingVisual Render(int index,int dpi);
}
public sealed class PdfSource : IPageSource
{
    private readonly PdfDocument _pdf;
    public PdfSource(string path,string password="")
    {
        try
        {
            var file=StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask().GetAwaiter().GetResult();
            _pdf=PdfDocument.LoadFromFileAsync(file,password).AsTask().GetAwaiter().GetResult();
        }
        catch(Exception e){throw new InvalidDataException("PDF не открыт: файл повреждён, защищён паролем или недоступен. "+e.Message,e);}
    }
    public int Count=>(int)_pdf.PageCount;
    public Size PageSize(int index){using var p=_pdf.GetPage((uint)index);return new Size(p.Size.Width,p.Size.Height);}
    public DrawingVisual Render(int index,int dpi)
    {
        using var page=_pdf.GetPage((uint)index);
        using var stream=new InMemoryRandomAccessStream();
        var opt=new PdfPageRenderOptions{DestinationWidth=(uint)Math.Max(1,Math.Ceiling(page.Size.Width*dpi/96)),DestinationHeight=(uint)Math.Max(1,Math.Ceiling(page.Size.Height*dpi/96))};
        if((long)opt.DestinationWidth*opt.DestinationHeight>180_000_000) throw new InvalidOperationException("Страница слишком большая для выбранного DPI. Уменьшите разрешение.");
        page.RenderToStreamAsync(stream,opt).AsTask().GetAwaiter().GetResult();
        stream.Seek(0);using var readable=stream.AsStreamForRead();
        var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=readable;bitmap.EndInit();bitmap.Freeze();
        var visual=new DrawingVisual();using(var dc=visual.RenderOpen()) dc.DrawImage(bitmap,new Rect(0,0,page.Size.Width,page.Size.Height));
        return visual;
    }
    public void Dispose() { /* PdfDocument has no IDisposable; page and stream handles are scoped above. */ }
}
public sealed class ImageSource : IPageSource
{
    private readonly BitmapDecoder _decoder;
    private readonly Stream _stream;
    public ImageSource(string path)
    {
        _stream=File.OpenRead(path);
        try{_decoder=BitmapDecoder.Create(_stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnDemand);}
        catch{_stream.Dispose();throw new InvalidDataException("Изображение повреждено или в Windows отсутствует нужный кодек.");}
    }
    public int Count=>_decoder.Frames.Count;
    public Size PageSize(int index)
    {
        var f=_decoder.Frames[index];return new Size(f.PixelWidth*96/(f.DpiX>0?f.DpiX:96),f.PixelHeight*96/(f.DpiY>0?f.DpiY:96));
    }
    public DrawingVisual Render(int index,int dpi)
    {
        var visual=new DrawingVisual();using(var dc=visual.RenderOpen())dc.DrawImage(_decoder.Frames[index],new Rect(new Point(),PageSize(index)));return visual;
    }
    public void Dispose()=>_stream.Dispose();
}
public sealed class XpsSource : IPageSource
{
    private readonly XpsDocument _document;
    private readonly DocumentPaginator _paginator;
    public XpsSource(string path)
    {
        _document=new XpsDocument(path,FileAccess.Read);
        _paginator=_document.GetFixedDocumentSequence().DocumentPaginator;_paginator.ComputePageCount();
    }
    public int Count=>_paginator.PageCount;
    public Size PageSize(int index){using var p=_paginator.GetPage(index);return p.Size;}
    public DrawingVisual Render(int index,int dpi)
    {
        // Capture the page before releasing the DocumentPage; XPS vectors are retained in the visual brush.
        var p=_paginator.GetPage(index);
        var v=new DrawingVisual();using(var dc=v.RenderOpen()) dc.DrawRectangle(new VisualBrush(p.Visual){Stretch=Stretch.Fill},null,new Rect(new Point(),p.Size));return v;
    }
    public void Dispose()=>_document.Close();
}
public sealed class TextSource : IPageSource
{
    private readonly DocumentPaginator _paginator;
    public TextSource(string text,string title="")
    {
        var document=new FlowDocument{FontFamily=new FontFamily("Consolas"),FontSize=12,PageWidth=793.7,PageHeight=1122.5,PagePadding=new Thickness(38),ColumnWidth=double.PositiveInfinity};
        if(title.Length>0)document.Blocks.Add(new Paragraph(new Run(title)){FontFamily=new FontFamily("Segoe UI"),FontSize=19,FontWeight=FontWeights.Bold});
        document.Blocks.Add(new Paragraph(new Run(text)){Margin=new Thickness(0)});
        _paginator=((IDocumentPaginatorSource)document).DocumentPaginator;_paginator.PageSize=new Size(793.7,1122.5);_paginator.ComputePageCount();
    }
    public int Count=>_paginator.PageCount;
    public Size PageSize(int index)=>_paginator.GetPage(index).Size;
    public DrawingVisual Render(int index,int dpi)
    {
        var page=_paginator.GetPage(index);var v=new DrawingVisual();using(var dc=v.RenderOpen())dc.DrawRectangle(new VisualBrush(page.Visual){Stretch=Stretch.Fill},null,new Rect(new Point(),page.Size));return v;
    }
    public void Dispose(){}
}
