using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using GreenBatchPrint.Models;
namespace GreenBatchPrint.Printing;
// Joins several documents into one print job. Copies are written out page by page when asked,
// so documents with different copy counts can share a job.
public sealed class BatchPaginator : DocumentPaginator
{
    private readonly IReadOnlyList<(SheetPaginator Pages,PrintSettings Settings)> _parts;
    private readonly List<(int Part,int Side)> _pages=[];
    private readonly Rect _printable;
    public BatchPaginator(IReadOnlyList<(SheetPaginator Pages,PrintSettings Settings)> parts,Size paper,Rect printable,bool expandCopies)
    {
        _parts=parts;PageSize=paper;_printable=printable;
        for(int part=0;part<parts.Count;part++)
        {
            var s=parts[part].Settings;int perSheet=s.Duplex==DuplexMode.Нет?1:2,copies=expandCopies?s.Copies:1;
            var sides=Enumerable.Range(0,parts[part].Pages.PageCount).ToList();
            // The next document or copy must not start on the back of the previous one.
            if(perSheet==2&&sides.Count%2==1&&(parts.Count>1||copies>1))sides.Add(-1);
            var sheets=sides.Chunk(perSheet).ToArray();
            var order=s.Collate?Enumerable.Repeat(sheets,copies).SelectMany(x=>x):sheets.SelectMany(x=>Enumerable.Repeat(x,copies));
            foreach(int side in order.SelectMany(x=>x))_pages.Add((part,side));
        }
    }
    // The document being rendered when GetPage throws.
    public int CurrentPart {get;private set;}
    public override bool IsPageCountValid=>true;
    public override int PageCount=>_pages.Count;
    public override Size PageSize {get;set;}
    public override IDocumentPaginatorSource Source=>null!;
    public override DocumentPage GetPage(int pageNumber)
    {
        if(pageNumber<0||pageNumber>=PageCount)return DocumentPage.Missing;
        var (part,side)=_pages[pageNumber];CurrentPart=part;
        if(side<0)
        {
            var blank=new DrawingVisual();using(var dc=blank.RenderOpen())dc.DrawRectangle(Brushes.White,null,new Rect(new Point(),PageSize));
            return new DocumentPage(blank,PageSize,new Rect(new Point(),PageSize),_printable);
        }
        return _parts[part].Pages.GetPage(side);
    }
}
