using GreenBatchPrint.Models;
namespace GreenBatchPrint.Printing;
public static class PageSelection
{
    public static int[] Parse(PrintSettings s,int total)
    {
        if(total<1) throw new InvalidDataException("В документе нет страниц.");
        var values=new SortedSet<int>();
        if(string.IsNullOrWhiteSpace(s.Range)||s.Range.Trim().Equals("все",StringComparison.OrdinalIgnoreCase))
            for(int i=0;i<total;i++) values.Add(i);
        else foreach(var chunk in s.Range.Replace(';',',').Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
        {
            var pair=chunk.Split('-');
            if(pair.Length>2||!int.TryParse(pair[0],out int first)||first<1||first>total) throw new ArgumentException($"Диапазон «{chunk}» вне документа ({total} стр.).");
            int last=first;
            if(pair.Length==2 && (!int.TryParse(pair[1],out last)||last<first||last>total)) throw new ArgumentException($"Неверный диапазон «{chunk}».");
            for(int i=first;i<=last;i++) values.Add(i-1);
        }
        IEnumerable<int> result=values.Where(i=>s.Subset==PageSubset.Все||(s.Subset==PageSubset.Нечетные?(i%2==0):(i%2==1)));
        if(s.Reverse) result=result.Reverse();
        var array=result.ToArray(); if(array.Length==0) throw new ArgumentException("Диапазон не содержит страниц.");return array;
    }
    public static List<int[]> Sides(PrintSettings s,int[] pages)
    {
        if(!s.Booklet) return pages.Chunk(s.PagesPerSheet).ToList();
        int count=(pages.Length+3)/4*4;
        var padded=Enumerable.Range(0,count).Select(i=>i<pages.Length?pages[i]:-1).ToArray();
        var sides=new List<int[]>();
        for(int i=0;i<count/4;i++)
        {
            var front=new[]{padded[count-1-2*i],padded[2*i]};
            var back=new[]{padded[2*i+1],padded[count-2-2*i]};
            if(s.RightBinding){Array.Reverse(front);Array.Reverse(back);}
            sides.Add(front);sides.Add(back);
        }
        return sides;
    }
    public static int Sheets(PrintSettings s,int pages)
    {
        int sides=Sides(s,Parse(s,pages)).Count;
        return checked((s.Duplex==DuplexMode.Нет?sides:(sides+1)/2)*s.Copies);
    }
}
