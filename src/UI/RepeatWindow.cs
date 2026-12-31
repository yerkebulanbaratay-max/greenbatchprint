using System.Windows;
using System.Windows.Controls;
namespace GreenBatchPrint.UI;
public enum RepeatChoice { Cancel, Skip, PrintAll }
public sealed class RepeatWindow : Window
{
    public RepeatChoice Choice {get;private set;}
    public RepeatWindow(IReadOnlyList<string> repeats,int total)
    {
        Title="Повторная печать — Тираж";Width=640;Height=430;MinWidth=560;MinHeight=300;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;
        int fresh=total-repeats.Count;
        var root=new DockPanel{Margin=new Thickness(18)};
        var heading=new StackPanel{Margin=new Thickness(0,0,0,12)};
        heading.Children.Add(new TextBlock{Text=$"Уже печатались или повторяются в списке: {repeats.Count} из {total}",FontSize=18,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
        heading.Children.Add(new TextBlock{Text="Дата — когда документ был передан в Windows. Выход бумаги из принтера программа не проверяет.",TextWrapping=TextWrapping.Wrap,Foreground=(System.Windows.Media.Brush)Application.Current.FindResource("Muted"),Margin=new Thickness(0,6,0,0)});
        DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=System.Windows.HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)};
        void Add(string text,RepeatChoice choice,bool primary=false)
        {
            var button=new Button{Content=text,IsDefault=primary,IsCancel=choice==RepeatChoice.Cancel};
            if(primary)button.Style=(Style)Application.Current.FindResource("Primary");
            button.Click+=(_,_)=>{Choice=choice;DialogResult=choice!=RepeatChoice.Cancel;};
            buttons.Children.Add(button);
        }
        Add("Отмена",RepeatChoice.Cancel);
        Add($"Напечатать все ({total})",RepeatChoice.PrintAll);
        Add(fresh>0?$"Только новые ({fresh})":"Не печатать повторы",RepeatChoice.Skip,true);
        DockPanel.SetDock(buttons,Dock.Bottom);root.Children.Add(buttons);
        root.Children.Add(new ListBox{ItemsSource=repeats});
        Content=root;
    }
}
