using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GreenBatchPrint.DocumentHandlers;
using GreenBatchPrint.Models;

namespace GreenBatchPrint.Printing;
public sealed class SheetPaginator : DocumentPaginator
{
    private readonly IPageSource _source;
    private readonly PrintSettings _s;
    private readonly List<int[]> _sides;
    private readonly Rect _printable;
    private readonly string _name;
    private readonly CancellationToken _token;
    private readonly Action? _wait;
    public SheetPaginator(IPageSource source,PrintSettings settings,Size paper,Rect printable,string name,CancellationToken token,Action? wait=null)
    {
        _source=source;_s=settings;PageSize=paper;_printable=printable;_name=name;_token=token;_wait=wait;
        _sides=PageSelection.Sides(settings,PageSelection.Parse(settings,source.Count));
    }
    public override bool IsPageCountValid=>true;
    public override int PageCount=>_sides.Count;
    public override Size PageSize {get;set;}
    public override IDocumentPaginatorSource Source=>null!;
    private static double Mm(double mm)=>mm*96/25.4;
    private static double Position(AlignMode align,double extra)=>align==AlignMode.Центр?extra/2:align==AlignMode.Конец?extra:0;
    public override DocumentPage GetPage(int pageNumber)
    {
        _token.ThrowIfCancellationRequested();_wait?.Invoke();
        if(pageNumber<0||pageNumber>=PageCount)return DocumentPage.Missing;
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White,null,new Rect(new Point(),PageSize));
            double left=Math.Max(_printable.Left,Mm(_s.MarginLeft)),top=Math.Max(_printable.Top,Mm(_s.MarginTop));
            double right=Math.Min(_printable.Right,PageSize.Width-Mm(_s.MarginRight)),bottom=Math.Min(_printable.Bottom,PageSize.Height-Mm(_s.MarginBottom));
            if(right-left<10||bottom-top<10)throw new ArgumentException("Поля не оставляют места для печати.");
            var area=new Rect(left,top,right-left,bottom-top);
            if(_s.WatermarkBehind)Stamp(dc,area);
            int slots=_s.Booklet?2:_s.PagesPerSheet;
            int cols=slots switch{1=>1,2=>2,4=>2,6=>2,9=>3,16=>4,_=>1};
            int rows=(int)Math.Ceiling((double)slots/cols);
            double width=area.Width/cols,height=area.Height/rows;
            for(int j=0;j<_sides[pageNumber].Length;j++)
            {
                int page=_sides[pageNumber][j];if(page<0)continue;
                var cell=new Rect(area.X+j%cols*width,area.Y+j/cols*height,width,height);
                var size=_source.PageSize(page);
                var content=_source.Render(page,_s.Dpi);
                int rotation=_s.Rotation;
                if(_s.Orientation==PageOrientation.Авто&&rotation==0&&((size.Width>size.Height)!=(cell.Width>cell.Height)))rotation=90;
                var rotate=new RotateTransform(rotation);
                Rect bounds=rotate.TransformBounds(new Rect(new Point(),size));
                double fit=Math.Min(cell.Width/bounds.Width,cell.Height/bounds.Height);
                double scale=_s.Scale switch{ScaleMode.РеальныйРазмер=>1,ScaleMode.Процент=>_s.ScalePercent/100,ScaleMode.Уменьшить=>Math.Min(1,fit),_=>fit};
                double x=cell.X+Position(_s.Horizontal,cell.Width-bounds.Width*scale)+Mm(_s.OffsetX);
                double y=cell.Y+Position(_s.Vertical,cell.Height-bounds.Height*scale)+Mm(_s.OffsetY);
                var transform=new TransformGroup();transform.Children.Add(rotate);transform.Children.Add(new TranslateTransform(-bounds.X,-bounds.Y));transform.Children.Add(new ScaleTransform(scale,scale));transform.Children.Add(new TranslateTransform(x,y));
                dc.PushClip(new RectangleGeometry(cell));dc.PushTransform(transform);
                dc.DrawRectangle(new VisualBrush(content){Stretch=Stretch.Fill},null,new Rect(new Point(),size));
                dc.Pop();dc.Pop();
                if(_s.PageBorder)dc.DrawRectangle(null,new Pen(Brushes.Gray,0.5),cell);
                if(_s.CropMarks)DrawCrop(dc,new Rect(x,y,bounds.Width*scale,bounds.Height*scale));
            }
            if(!_s.WatermarkBehind)Stamp(dc,area);
            void Line(string text,double y)
            {
                if(string.IsNullOrWhiteSpace(text))return;
                text=text.Replace("{file}",_name).Replace("{page}",(pageNumber+1).ToString()).Replace("{pages}",PageCount.ToString()).Replace("{date}",DateTime.Now.ToString("dd.MM.yyyy"));
                var ft=Text(text,10,Brushes.Black);ft.MaxTextWidth=area.Width;dc.DrawText(ft,new Point(area.X,y));
            }
            Line(_s.Header,area.Y);Line(_s.Footer,Math.Max(area.Y,area.Bottom-16));
        }
        if(_s.Color==ColorMode.ЧерноБелая)
        {
            var raster=Rasterize(visual,PageSize,_s.Dpi);
            var gray=new FormatConvertedBitmap(raster,PixelFormats.Gray8,null,0);gray.Freeze();
            var v=new DrawingVisual();using(var dc=v.RenderOpen())dc.DrawImage(gray,new Rect(new Point(),PageSize));visual=v;
        }
        return new DocumentPage(visual,PageSize,new Rect(new Point(),PageSize),_printable);
    }
    private static void DrawCrop(DrawingContext dc,Rect r)
    {
        var pen=new Pen(Brushes.Black,.5);
        foreach(var p in new[]{r.TopLeft,r.TopRight,r.BottomLeft,r.BottomRight})
        {
            double dx=p.X==r.Left?-1:1,dy=p.Y==r.Top?-1:1;
            dc.DrawLine(pen,new Point(p.X+dx*2,p.Y),new Point(p.X+dx*8,p.Y));
            dc.DrawLine(pen,new Point(p.X,p.Y+dy*2),new Point(p.X,p.Y+dy*8));
        }
    }
    private void Stamp(DrawingContext dc,Rect area)
    {
        if(string.IsNullOrWhiteSpace(_s.Watermark))return;
        byte gray=(byte)(255*(1-_s.WatermarkDarkness/100));
        var brush=new SolidColorBrush(Color.FromRgb(gray,gray,gray));
        var text=Text(_s.Watermark,_s.WatermarkSize*96/72,brush);
        double x=area.X+Position(_s.WatermarkHorizontal,area.Width-text.Width)+Mm(_s.WatermarkX);
        double y=area.Y+Position(_s.WatermarkVertical,area.Height-text.Height)+Mm(_s.WatermarkY);
        dc.PushTransform(new RotateTransform(_s.WatermarkAngle,x+text.Width/2,y+text.Height/2));
        if(_s.WatermarkOutline)dc.DrawGeometry(null,new Pen(brush,1),text.BuildGeometry(new Point(x,y)));
        else dc.DrawText(text,new Point(x,y));
        dc.Pop();
    }
    private static FormattedText Text(string text,double size,Brush brush)=>new(text,CultureInfo.GetCultureInfo("ru-RU"),FlowDirection.LeftToRight,new Typeface("Segoe UI"),size,brush,1);
    public static BitmapSource Rasterize(Visual visual,Size size,int dpi)
    {
        int width=Math.Max(1,(int)Math.Ceiling(size.Width*dpi/96)),height=Math.Max(1,(int)Math.Ceiling(size.Height*dpi/96));
        if((long)width*height>180_000_000)throw new InvalidOperationException("Слишком большая страница. Уменьшите DPI.");
        var bitmap=new RenderTargetBitmap(width,height,dpi,dpi,PixelFormats.Pbgra32);bitmap.Render(visual);bitmap.Freeze();return bitmap;
    }
}
