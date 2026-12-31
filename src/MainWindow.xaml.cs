using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GreenBatchPrint.Models;
using GreenBatchPrint.Printing;
using GreenBatchPrint.Infrastructure;
using GreenBatchPrint.Logging;
using GreenBatchPrint.Settings;
using GreenBatchPrint.UI;
using GreenBatchPrint.ViewModels;
using Forms=System.Windows.Forms;

namespace GreenBatchPrint;
public partial class MainWindow : Window
{
    private readonly MainViewModel _vm=new();
    private readonly Forms.NotifyIcon _tray;
    private readonly System.Drawing.Icon? _trayIcon;
    private readonly DispatcherTimer _poll=new(){Interval=TimeSpan.FromSeconds(4)};
    private bool _polling,_exit,_ending;
    private Point _dragStart;
    private DocumentItem? _dragItem;
    private PreviewWindow? _previewWindow;
    public MainWindow()
    {
        InitializeComponent();DataContext=_vm;
        // Give the file name room first: secondary columns appear only when the list is wide enough.
        FileGrid.SizeChanged+=(_,e)=>
        {
            if(!e.WidthChanged)return;
            foreach(var column in FileGrid.Columns)
            {
                double needed=(column.Header as string) switch{"Размер"=>1080,"Изменён" or "Тип" or "Лоток"=>860,_=>0};
                column.Visibility=e.NewSize.Width>=needed?Visibility.Visible:Visibility.Collapsed;
            }
        };
        Title="Тираж "+typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
        _trayIcon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        _tray=new Forms.NotifyIcon{Text="Тираж",Icon=_trayIcon??System.Drawing.SystemIcons.Application,Visible=true};
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть",null,(_,_)=>Dispatcher.Invoke(Restore));
        menu.Items.Add("Пауза / продолжить",null,async(_,_)=>await Dispatcher.InvokeAsync(_vm.Pause).Task.Unwrap());
        menu.Items.Add("Остановить",null,async(_,_)=>await Dispatcher.InvokeAsync(_vm.Stop).Task.Unwrap());
        menu.Items.Add("Выход",null,(_,_)=>Dispatcher.Invoke(()=>{_exit=true;Close();}));
        _tray.ContextMenuStrip=menu;_tray.DoubleClick+=(_,_)=>Dispatcher.Invoke(Restore);
        _vm.ReportReady+=text=>{ReportText.Text=text;ReportPanel.Visibility=Visibility.Visible;};
        // The installer asks a running copy to exit through the same request as Windows shutdown.
        Application.Current.SessionEnding+=(_,e)=>
        {
            if(!_vm.Busy){_ending=true;return;}
            e.Cancel=true;_vm.Info="Идёт печать. Закрытие отложено: дождитесь завершения или остановите очередь.";
        };
        _vm.ConfirmRepeat=(repeats,total)=>
        {
            if(!IsVisible||WindowState==WindowState.Minimized)Restore();
            var window=new RepeatWindow(repeats,total){Owner=this};window.ShowDialog();return window.Choice;
        };
        _poll.Tick+=async(_,_)=>{if(_polling)return;_polling=true;try{await _vm.Poll();}catch(Exception e){_vm.Error(e);}finally{_polling=false;}};
        Loaded+=async(_,_)=>{await _vm.Initialize();_poll.Start();if(Environment.GetCommandLineArgs().Contains("--tray"))Hide();};
        PreviewKeyDown+=async(_,e)=>
        {
            if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.O){AddFiles_Click(this,new());e.Handled=true;}
            else if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.P){await _vm.Print();e.Handled=true;}
            else if(e.Key==Key.Delete&&FileGrid.IsKeyboardFocusWithin&&Keyboard.FocusedElement is not TextBox){RemoveSelected_Click(this,new());e.Handled=true;}
        };
    }
    private void Restore(){Show();WindowState=WindowState.Normal;Activate();}
    private bool Editable()=>!_vm.Busy&&!_vm.Loading;
    private async void AddFiles_Click(object sender,RoutedEventArgs e)
    {
        if(!Editable())return;
        var dialog=new Microsoft.Win32.OpenFileDialog{Multiselect=true,Filter="Поддерживаемые документы|"+string.Join(";",DocumentHandlers.DocumentFactory.Extensions.Select(x=>"*"+x))+"|Все файлы|*.*"};
        if(dialog.ShowDialog(this)==true)await _vm.Add(dialog.FileNames);
    }
    private async void AddFolder_Click(object sender,RoutedEventArgs e)
    {
        if(!Editable())return;
        var dialog=new Microsoft.Win32.OpenFolderDialog{Title="Добавить папку",Multiselect=false};
        if(dialog.ShowDialog(this)==true)await _vm.Add([dialog.FolderName]);
    }
    private async void Window_Drop(object sender,DragEventArgs e)
    {if(Editable()&&e.Data.GetDataPresent(DataFormats.FileDrop)){e.Handled=true;await _vm.Add((string[])e.Data.GetData(DataFormats.FileDrop));}}
    private async void Print_Click(object sender,RoutedEventArgs e)
    {FileGrid.CommitEdit(DataGridEditingUnit.Cell,true);FileGrid.CommitEdit(DataGridEditingUnit.Row,true);ReportPanel.Visibility=Visibility.Collapsed;await _vm.Print();}
    private async void Pause_Click(object sender,RoutedEventArgs e)=>await _vm.Pause();
    private async void Stop_Click(object sender,RoutedEventArgs e)=>await _vm.Stop();
    private async void Retry_Click(object sender,RoutedEventArgs e)=>await _vm.Print(true);
    private async void RefreshPrinters_Click(object sender,RoutedEventArgs e)=>await _vm.RefreshPrinters();
    private async void Capabilities_Click(object sender,RoutedEventArgs e)
    {try{ShowText("Возможности принтера",await Sta.Run(()=>PrinterService.Capabilities(_vm.Printer)));}catch(Exception ex){_vm.Error(ex);}}
    private void PrinterSettings_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            using var q=PrinterService.Open(_vm.Printer);
            var s=_vm.Settings.Print;
            var current=q.UserPrintTicket??q.DefaultPrintTicket;
            if(s.DriverTicketXml.Length>0){using var input=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(s.DriverTicketXml));current=new System.Printing.PrintTicket(input);}
            string? xml=DriverDialog.Show(new WindowInteropHelper(this).Handle,_vm.Printer,current);
            if(xml!=null)
            {
                using var input=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml));var ticket=new System.Printing.PrintTicket(input);
                s.DriverTicketXml=xml;s.Copies=ticket.CopyCount??s.Copies;
                s.Duplex=ticket.Duplexing switch{System.Printing.Duplexing.TwoSidedLongEdge=>DuplexMode.ДлиннаяСторона,System.Printing.Duplexing.TwoSidedShortEdge=>DuplexMode.КороткаяСторона,_=>DuplexMode.Нет};
                s.Color=ticket.OutputColor==System.Printing.OutputColor.Color?ColorMode.Цветная:ticket.OutputColor is System.Printing.OutputColor.Grayscale or System.Printing.OutputColor.Monochrome?ColorMode.ЧерноБелая:ColorMode.КакВДрайвере;
                s.Orientation=ticket.PageOrientation is System.Printing.PageOrientation.Landscape or System.Printing.PageOrientation.ReverseLandscape?PageOrientation.Альбомная:PageOrientation.Книжная;
                s.Paper=PaperKind.КакВДрайвере;s.Tray="";s.Collate=ticket.Collation==System.Printing.Collation.Collated;
                _vm.Save();_vm.UpdateTotals();
            }
        }catch(Exception ex){_vm.Error(ex);}
    }
    private async void Settings_Click(object sender,RoutedEventArgs e)
    {
        if(!Editable())return;
        var editor=new SettingsWindow(_vm.Settings.Print,_vm.Settings){Owner=this};
        if(editor.ShowDialog()!=true)return;
        _vm.Settings=editor.AppConfig!;_vm.Settings.Print=editor.Print;
        ApplyStartup();_vm.SettingsChanged();_vm.Save();_vm.UpdateTotals();await _vm.PreviewAsync();
    }
    private void ApplyStartup()
    {
        try
        {
            using var key=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if(_vm.Settings.Startup)key.SetValue("GreenBatchPrint","\""+Environment.ProcessPath+"\" --tray");
            else key.DeleteValue("GreenBatchPrint",false);
        }catch(Exception e){_vm.Error(e);}
    }
    private void Clear_Click(object sender,RoutedEventArgs e)
    {if(!Editable())return;_vm.Documents.Clear();_vm.Selected=null;_vm.UpdateTotals();_vm.Save();}
    private void RowRemove_Click(object sender,RoutedEventArgs e)
    {if(Editable()&&((FrameworkElement)sender).DataContext is DocumentItem d){_vm.Documents.Remove(d);_vm.UpdateTotals();_vm.Save();}}
    private void RemoveSelected_Click(object sender,RoutedEventArgs e)
    {if(!Editable())return;foreach(var d in FileGrid.SelectedItems.Cast<DocumentItem>().ToArray())_vm.Documents.Remove(d);_vm.UpdateTotals();_vm.Save();}
    private void SelectAll_Click(object sender,RoutedEventArgs e)
    {foreach(var d in _vm.Documents)d.Included=((CheckBox)sender).IsChecked==true;_vm.UpdateTotals();}
    private async void RowSettings_Click(object sender,RoutedEventArgs e)
    {if(Editable()&&((FrameworkElement)sender).DataContext is DocumentItem d)await EditDocuments([d]);}
    private async void DocumentSettings_Click(object sender,RoutedEventArgs e)
    {if(Editable())await EditDocuments(FileGrid.SelectedItems.Cast<DocumentItem>().ToArray());}
    private async Task EditDocuments(DocumentItem[] docs)
    {
        if(docs.Length==0)return;
        var editor=new SettingsWindow(docs[0].Effective(_vm.Settings.Print)){Owner=this,Title="Настройки документов"};
        if(editor.ShowDialog()!=true)return;
        foreach(var d in docs){d.Custom=editor.Print.Clone();d.CopiesOverride="";d.RangeOverride="";d.TrayOverride="";}
        _vm.UpdateTotals();_vm.Save();await _vm.PreviewAsync();
    }
    private async void ResetDocument_Click(object sender,RoutedEventArgs e)
    {
        if(!Editable())return;
        foreach(var d in FileGrid.SelectedItems.Cast<DocumentItem>()){d.Custom=null;d.CopiesOverride="";d.RangeOverride="";d.TrayOverride="";}
        _vm.UpdateTotals();_vm.Save();await _vm.PreviewAsync();
    }
    private void OpenDocument_Click(object sender,RoutedEventArgs e)
    {if(_vm.Selected!=null)try{Process.Start(new ProcessStartInfo(_vm.Selected.Path){UseShellExecute=true});}catch(Exception ex){_vm.Error(ex);}}
    private async void Password_Click(object sender,RoutedEventArgs e)
    {
        if(_vm.Selected is not { } d||!Editable())return;
        var box=new PasswordBox{Margin=new Thickness(12)};
        var panel=new DockPanel();var ok=new Button{Content="Применить",Margin=new Thickness(12),IsDefault=true};
        var window=new Window{Title="Пароль PDF (не сохраняется)",Owner=this,Width=400,Height=155,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        DockPanel.SetDock(ok,Dock.Bottom);panel.Children.Add(ok);panel.Children.Add(box);window.Content=panel;ok.Click+=(_,_)=>window.DialogResult=true;
        if(window.ShowDialog()==true){d.Password=box.Password;await _vm.Analyze([d]);await _vm.PreviewAsync();}
    }
    private void MoveUp_Click(object sender,RoutedEventArgs e)=>Move(-1);
    private void MoveDown_Click(object sender,RoutedEventArgs e)=>Move(1);
    private void Move(int delta)
    {
        if(!Editable())return;
        var selected=FileGrid.SelectedItems.Cast<DocumentItem>().OrderBy(d=>_vm.Documents.IndexOf(d)).ToArray();
        if(delta>0)Array.Reverse(selected);
        foreach(var d in selected){int old=_vm.Documents.IndexOf(d),next=old+delta;if(next>=0&&next<_vm.Documents.Count)_vm.Documents.Move(old,next);}
        _vm.Save();
    }
    private void FileGrid_Sorting(object sender,DataGridSortingEventArgs e)
    {
        e.Handled=true;if(!Editable())return;
        string property=e.Column.SortMemberPath;
        if(string.IsNullOrEmpty(property)&&e.Column is DataGridBoundColumn b&&b.Binding is System.Windows.Data.Binding binding)property=binding.Path.Path;
        var prop=typeof(DocumentItem).GetProperty(property);if(prop==null)return;
        bool ascending=e.Column.SortDirection!=ListSortDirection.Ascending;
        var sorted=(ascending?_vm.Documents.OrderBy(d=>prop.GetValue(d)):_vm.Documents.OrderByDescending(d=>prop.GetValue(d))).ToArray();
        for(int i=0;i<sorted.Length;i++)_vm.Documents.Move(_vm.Documents.IndexOf(sorted[i]),i);
        foreach(var col in FileGrid.Columns)col.SortDirection=null;
        e.Column.SortDirection=ascending?ListSortDirection.Ascending:ListSortDirection.Descending;_vm.Save();
    }
    private void Grid_MouseDown(object sender,MouseButtonEventArgs e)
    {
        _dragStart=e.GetPosition(FileGrid);
        var source=e.OriginalSource as DependencyObject;
        _dragItem=FindParent<DataGridRow>(source)?.Item as DocumentItem;
        if(FindParent<TextBox>(source)!=null||FindParent<Button>(source)!=null||FindParent<CheckBox>(source)!=null)_dragItem=null;
    }
    private void Grid_MouseMove(object sender,MouseEventArgs e)
    {
        if(!Editable()||_dragItem==null||e.LeftButton!=MouseButtonState.Pressed)return;
        var p=e.GetPosition(FileGrid);
        if(Math.Abs(p.Y-_dragStart.Y)<SystemParameters.MinimumVerticalDragDistance)return;
        var item=_dragItem;_dragItem=null;DragDrop.DoDragDrop(FileGrid,new DataObject(typeof(DocumentItem),item),DragDropEffects.Move);
    }
    private void Grid_Drop(object sender,DragEventArgs e)
    {
        if(!Editable()||!e.Data.GetDataPresent(typeof(DocumentItem)))return;
        var item=(DocumentItem)e.Data.GetData(typeof(DocumentItem));
        var target=FindParent<DataGridRow>(e.OriginalSource as DependencyObject)?.Item as DocumentItem;
        if(target!=null&&item!=target)_vm.Documents.Move(_vm.Documents.IndexOf(item),_vm.Documents.IndexOf(target));
        e.Handled=true;_vm.Save();
    }
    private static T? FindParent<T>(DependencyObject? current) where T:DependencyObject
    {
        while(current!=null){if(current is T found)return found;current=current is Visual||current is System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(current):LogicalTreeHelper.GetParent(current);}
        return null;
    }
    private void SaveList_Click(object sender,RoutedEventArgs e)
    {
        var d=new Microsoft.Win32.SaveFileDialog{Filter="Список документов|*.gbqueue",FileName="Документы.gbqueue"};
        if(d.ShowDialog(this)==true)try{Store.Write(d.FileName,_vm.Documents.ToArray());}catch(Exception ex){_vm.Error(ex);}
    }
    private async void LoadList_Click(object sender,RoutedEventArgs e)
    {
        if(!Editable())return;
        var dialog=new Microsoft.Win32.OpenFileDialog{Filter="Список документов|*.gbqueue;*.json"};if(dialog.ShowDialog(this)!=true)return;
        try
        {
            var list=JsonSerializer.Deserialize<List<DocumentItem>>(File.ReadAllText(dialog.FileName))??[];
            await _vm.RestoreList(list);
        }catch(Exception ex){_vm.Error(ex);}
    }
    private void SaveProfile_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new Microsoft.Win32.SaveFileDialog{Filter="Профиль печати|*.gbprofile",FileName="Профиль.gbprofile"};
        if(dialog.ShowDialog(this)==true)try{Store.Write(dialog.FileName,_vm.Settings.Print);}catch(Exception ex){_vm.Error(ex);}
    }
    private async void LoadProfile_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new Microsoft.Win32.OpenFileDialog{Filter="Профиль печати|*.gbprofile;*.json"};if(dialog.ShowDialog(this)!=true)return;
        try{var s=JsonSerializer.Deserialize<PrintSettings>(File.ReadAllText(dialog.FileName))??throw new Exception("Пустой профиль.");s.Validate();_vm.Settings.Print=s;_vm.SettingsChanged();_vm.Save();_vm.UpdateTotals();await _vm.PreviewAsync();}catch(Exception ex){_vm.Error(ex);}
    }
    private void ExportLog_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new Microsoft.Win32.SaveFileDialog{Filter="Журнал|*.txt",FileName=$"Тираж-{DateTime.Now:yyyyMMdd}.txt"};
        if(dialog.ShowDialog(this)==true)try{File.WriteAllText(dialog.FileName,File.Exists(Journal.FilePath)?File.ReadAllText(Journal.FilePath):"Журнал пуст.");}catch(Exception ex){_vm.Error(ex);}
    }
    private void History_Click(object sender,RoutedEventArgs e)
    {
        string path=Path.Combine(Store.Root,"history.jsonl");var lines=new List<string>();
        if(File.Exists(path))foreach(string line in File.ReadLines(path).TakeLast(2000))
        {
            try{using var doc=JsonDocument.Parse(line);var r=doc.RootElement;lines.Add($"{r.GetProperty("Time").GetDateTime():g}  {r.GetProperty("File").GetString()}\n{r.GetProperty("Printer").GetString()} · Задание {r.GetProperty("JobId")} · {r.GetProperty("Status").GetString()}\n");}catch{}
        }
        ShowText("История — последние 2000 записей",lines.Count==0?"История пуста.":string.Join("\n",lines));
    }
    private async void Analyze_Click(object sender,RoutedEventArgs e){if(Editable())await _vm.Analyze(_vm.Documents.ToArray());}
    private async void Color_Click(object sender,RoutedEventArgs e)=>await _vm.ColorCount();
    private void About_Click(object sender,RoutedEventArgs e)=>ShowText("О программе «Тираж»",
        "Самостоятельное Windows-приложение для пакетной печати.\n\nPDF — Windows PDF; изображения — кодеки Windows.\nOffice, HTML, Markdown, CSV — LibreOffice (бесплатно).\nДополнительно: Microsoft Office, Visio или AutoCAD для соответствующих режимов.\n\nФайлы обрабатываются локально. История и настройки:\n"+Store.Root+"\n\nСборка не является подтверждением функциональной проверки. Полное соответствие оригиналу 1:1 ещё не подтверждено.\nИсходный код и список ограничений находятся рядом с папкой app.");
    private void Watch_Click(object sender,RoutedEventArgs e){try{_vm.ToggleWatch();}catch(Exception ex){_vm.Error(ex);}}
    private async void PreviousPage_Click(object sender,RoutedEventArgs e)=>await _vm.PreviewAsync(-1);
    private async void NextPage_Click(object sender,RoutedEventArgs e)=>await _vm.PreviewAsync(1);
    private void PreviewLarge_Click(object sender,MouseButtonEventArgs e)=>OpenPreview();
    private void OpenPreview_Click(object sender,RoutedEventArgs e)=>OpenPreview();
    private void OpenPreview()
    {
        if(_previewWindow!=null){_previewWindow.Activate();return;}
        _previewWindow=new PreviewWindow(_vm){Owner=this};
        _previewWindow.Closed+=(_,_)=>_previewWindow=null;
        _previewWindow.Show();
        if(_vm.Selected==null)_vm.Selected=_vm.Documents.FirstOrDefault();
        else if(_vm.Preview==null&&!_vm.PreviewLoading)_ = _vm.PreviewAsync();
    }
    private void More_Click(object sender,RoutedEventArgs e){var b=(Button)sender;b.ContextMenu.PlacementTarget=b;b.ContextMenu.IsOpen=true;}
    private void CloseReport_Click(object sender,RoutedEventArgs e)=>ReportPanel.Visibility=Visibility.Collapsed;
    private void Minimize_Click(object sender,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    private void Maximize_Click(object sender,RoutedEventArgs e)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
    private void Close_Click(object sender,RoutedEventArgs e)=>Close();
    private void ShowText(string title,string text)=>new Window{Owner=this,Title=title,Width=780,Height=540,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=new TextBox{Text=text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalContentAlignment=System.Windows.VerticalAlignment.Top,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(15)}}.Show();
    private void Window_Closing(object? sender,CancelEventArgs e)
    {
        if(!_ending&&(_vm.Busy||_vm.Loading)){e.Cancel=true;Hide();_vm.Info="Обработка продолжается. Для выхода дождитесь завершения или остановите очередь.";return;}
        if(!_ending&&_vm.Settings.CloseToTray&&!_exit){e.Cancel=true;Hide();return;}
        _poll.Stop();_vm.Dispose();_tray.Dispose();_trayIcon?.Dispose();Application.Current.Shutdown();
    }
}
