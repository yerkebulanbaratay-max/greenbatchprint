using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GreenBatchPrint.Models;
using GreenBatchPrint.Settings;
namespace GreenBatchPrint.UI;
public sealed class SettingsWindow : Window
{
    private sealed record Choice(object Value,string Label);
    private static string EnumLabel(object value)=>value.ToString() switch
    {
        "КакВДрайвере"=>"Как в драйвере","ДлиннаяСторона"=>"По длинной стороне","КороткаяСторона"=>"По короткой стороне",
        "ЧерноБелая"=>"Чёрно-белая","РеальныйРазмер"=>"Реальный размер","Нечетные"=>"Нечётные","Четные"=>"Чётные",
        "MicrosoftOffice"=>"Microsoft Office","Начало"=>"Слева / сверху","Конец"=>"Справа / снизу",_=>value.ToString()??""
    };
    public PrintSettings Print {get;private set;}
    public AppSettings? AppConfig {get;private set;}
    private readonly StackPanel _fields=new();
    private readonly ListBox _groups=new(){Width=142,BorderThickness=new Thickness(0),Background=Brushes.Transparent};
    private readonly TextBox _search=new(){Width=260,Margin=new Thickness(4),ToolTip="Найти настройку"};
    private readonly List<Action> _commit=[];
    public SettingsWindow(PrintSettings print,AppSettings? app=null)
    {
        Print=print.Clone();AppConfig=app?.Clone();
        Title="Настройки — Тираж";Width=840;Height=660;MinWidth=730;MinHeight=500;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(18)};
        var heading=new DockPanel{Margin=new Thickness(0,0,0,15)};
        DockPanel.SetDock(_search,Dock.Right);heading.Children.Add(_search);
        heading.Children.Add(new TextBlock{Text="Настройки",FontSize=19,FontWeight=FontWeights.SemiBold});
        DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);
        var bottom=new DockPanel{LastChildFill=false,Margin=new Thickness(0,14,0,0)};
        var accept=new Button{Content="Применить",MinWidth=100,Style=(Style)Application.Current.FindResource("Primary")};
        accept.Click+=(_,_)=>{try{Commit();Print.Validate();if(AppConfig!=null)AppConfig.Print=Print.Clone();DialogResult=true;}catch(Exception e){MessageBox.Show(this,e.Message,"Проверьте параметры");}};
        DockPanel.SetDock(accept,Dock.Right);bottom.Children.Add(accept);
        var cancel=new Button{Content="Отмена",IsCancel=true};DockPanel.SetDock(cancel,Dock.Right);bottom.Children.Add(cancel);
        var export=new Button{Content="Сохранить"};export.Click+=(_,_)=>Export();bottom.Children.Add(export);
        var import=new Button{Content="Загрузить"};import.Click+=(_,_)=>Import();bottom.Children.Add(import);
        var reset=new Button{Content="Сбросить"};reset.Click+=(_,_)=>{Print=new();if(AppConfig!=null)AppConfig=new();_commit.Clear();Render();};bottom.Children.Add(reset);
        DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        foreach(string group in new[]{"Общие","Страницы","Листы","Штампы","Файлы","Отчёты","Программа"})if(AppConfig!=null||group is not "Отчёты" and not "Программа")_groups.Items.Add(group);
        _groups.SelectionChanged+=(_,_)=>{try{Commit();Render();}catch(Exception e){MessageBox.Show(this,e.Message);}};
        _search.TextChanged+=(_,_)=>{try{Commit();Render();}catch{}};
        DockPanel.SetDock(_groups,Dock.Left);root.Children.Add(_groups);
        root.Children.Add(new ScrollViewer{Content=_fields,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(20,0,0,0)});
        Content=root;_groups.SelectedIndex=0;
    }
    private void Commit(){foreach(var action in _commit)action();}
    private void Render()
    {
        _fields.Children.Clear();_commit.Clear();
        var objects=AppConfig==null?new object[]{Print}:new object[]{Print,AppConfig};
        foreach(var obj in objects)foreach(var prop in obj.GetType().GetProperties())
        {
            var f=prop.GetCustomAttribute<FieldAttribute>();if(f==null)continue;
            bool search=!string.IsNullOrWhiteSpace(_search.Text);
            if(search?!f.Label.Contains(_search.Text,StringComparison.OrdinalIgnoreCase):f.Group!=_groups.SelectedItem?.ToString())continue;
            var row=new Grid{Margin=new Thickness(0,0,8,13)};
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(prop.PropertyType==typeof(string)?280:170)});
            if(prop.PropertyType==typeof(bool))
            {
                var check=new CheckBox{Content=f.Label,IsChecked=(bool?)prop.GetValue(obj),VerticalAlignment=VerticalAlignment.Center};
                Grid.SetColumnSpan(check,2);row.Children.Add(check);_commit.Add(()=>prop.SetValue(obj,check.IsChecked==true));
            }
            else
            {
                row.Children.Add(new TextBlock{Text=f.Label,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,12,0)});
                FrameworkElement input;
                if(prop.PropertyType.IsEnum)
                {
                    var choices=Enum.GetValues(prop.PropertyType).Cast<object>().Select(v=>new Choice(v,EnumLabel(v))).ToArray();
                    var combo=new ComboBox{ItemsSource=choices,DisplayMemberPath="Label",SelectedItem=choices.First(v=>v.Value.Equals(prop.GetValue(obj)))};
                    _commit.Add(()=>prop.SetValue(obj,((Choice)combo.SelectedItem).Value));input=combo;
                }
                else
                {
                    var text=new TextBox{Text=Convert.ToString(prop.GetValue(obj),CultureInfo.CurrentCulture)??""};
                    _commit.Add(()=>
                    {
                        try
                        {
                            object value=prop.PropertyType==typeof(string)?text.Text:prop.PropertyType==typeof(int)?(object)int.Parse(text.Text,CultureInfo.CurrentCulture):double.Parse(text.Text.Replace(',', '.'),CultureInfo.InvariantCulture);
                            prop.SetValue(obj,value);
                        }catch{throw new ArgumentException($"«{f.Label}»: неверное значение.");}
                    });input=text;
                }
                Grid.SetColumn(input,1);row.Children.Add(input);
            }
            _fields.Children.Add(row);
            if(f.Help.Length>0)_fields.Children.Add(new TextBlock{Text=f.Help,TextWrapping=TextWrapping.Wrap,Foreground=(System.Windows.Media.Brush)Application.Current.FindResource("Muted"),FontSize=11,Margin=new Thickness(0,-5,10,16)});
        }
    }
    private void Export()
    {
        try
        {
            Commit();Print.Validate();
            var dialog=new Microsoft.Win32.SaveFileDialog{Filter="Профиль JSON|*.json",FileName="Тираж-профиль.json"};
            if(dialog.ShowDialog(this)!=true)return;
            if(AppConfig!=null){AppConfig.Print=Print;Store.Write(dialog.FileName,AppConfig);}else Store.Write(dialog.FileName,Print);
        }catch(Exception e){MessageBox.Show(this,e.Message);}
    }
    private void Import()
    {
        var dialog=new Microsoft.Win32.OpenFileDialog{Filter="Профиль JSON|*.json"};if(dialog.ShowDialog(this)!=true)return;
        try
        {
            if(AppConfig!=null){AppConfig=System.Text.Json.JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(dialog.FileName))??throw new Exception("Пустой профиль.");Print=AppConfig.Print;}
            else Print=System.Text.Json.JsonSerializer.Deserialize<PrintSettings>(File.ReadAllText(dialog.FileName))??throw new Exception("Пустой профиль.");
            Print.Validate();_commit.Clear();Render();
        }catch(Exception e){MessageBox.Show(this,e.Message);}
    }
}
