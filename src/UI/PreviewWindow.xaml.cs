using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using GreenBatchPrint.ViewModels;

namespace GreenBatchPrint.UI;
public partial class PreviewWindow : Window
{
    private readonly MainViewModel _vm;
    private enum FitMode{Manual,Page,Width}
    private FitMode _fit=FitMode.Page;
    private bool _ready,_settingZoom,_dragging;
    private Point _dragStart;
    private double _dragX,_dragY;
    public PreviewWindow(MainViewModel vm)
    {
        _vm=vm;InitializeComponent();DataContext=vm;_ready=true;
        _vm.PropertyChanged+=Changed;
        Loaded+=(_,_)=>{UpdatePage();Fit();};
        Closed+=(_,_)=>{_vm.PropertyChanged-=Changed;PageSurface.ReleaseMouseCapture();};
        PreviewKeyDown+=async(_,e)=>
        {
            if(e.Key==Key.Escape){Close();e.Handled=true;return;}
            if(Keyboard.Modifiers==ModifierKeys.Control)
            {
                if(e.Key is Key.D0 or Key.NumPad0){_fit=FitMode.Page;Fit();e.Handled=true;}
                if(e.Key is Key.Add or Key.OemPlus){SetZoom(ZoomSlider.Value*1.2);e.Handled=true;}
                if(e.Key is Key.Subtract or Key.OemMinus){SetZoom(ZoomSlider.Value/1.2);e.Handled=true;}
                return;
            }
            if(Keyboard.FocusedElement is System.Windows.Controls.TextBox or System.Windows.Controls.ComboBox or System.Windows.Controls.Slider)return;
            if(e.Key==Key.Left&&_vm.CanPreviewPrevious){e.Handled=true;await _vm.PreviewAsync(-1);}
            if(e.Key==Key.Right&&_vm.CanPreviewNext){e.Handled=true;await _vm.PreviewAsync(1);}
        };
    }
    private void Changed(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName is nameof(MainViewModel.PreviewPage) or nameof(MainViewModel.Selected))UpdatePage();
        if(e.PropertyName==nameof(MainViewModel.Preview)&&_vm.Preview!=null)
        {UpdatePage();Dispatcher.BeginInvoke(new Action(()=>{Fit();Viewport.ScrollToTop();Viewport.ScrollToLeftEnd();}),DispatcherPriority.Loaded);}
    }
    private void UpdatePage()
    {
        PageInput.Text=_vm.PreviewPage==0?"":_vm.PreviewPage.ToString();
        Title=(_vm.Selected?.Name??"Предпросмотр")+" — Тираж";
    }
    private async Task GoToPage()
    {
        if(!_vm.CanPreviewPage)return;
        if(int.TryParse(PageInput.Text,out int page)&&page>=1&&page<=_vm.PreviewCount)
        {if(page!=_vm.PreviewPage)await _vm.PreviewPageAsync(page);}
        else UpdatePage();
    }
    private async void PageInput_KeyDown(object sender,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;await GoToPage();}}
    private async void PageInput_LostKeyboardFocus(object sender,KeyboardFocusChangedEventArgs e)=>await GoToPage();
    private async void Previous_Click(object sender,RoutedEventArgs e)=>await _vm.PreviewAsync(-1);
    private async void Next_Click(object sender,RoutedEventArgs e)=>await _vm.PreviewAsync(1);
    private void Fit()
    {
        if(!_ready||_fit==FitMode.Manual||_vm.Preview==null)return;
        double width=Math.Max(1,Viewport.ActualWidth-64)/_vm.PreviewWidth;
        double height=Math.Max(1,Viewport.ActualHeight-64)/_vm.PreviewHeight;
        _settingZoom=true;
        ZoomSlider.Value=Math.Clamp((_fit==FitMode.Page?Math.Min(width,height):width)*100,10,400);
        _settingZoom=false;
        ApplyZoom();
    }
    private void ApplyZoom()
    {
        if(!_ready)return;
        PageScale.ScaleX=PageScale.ScaleY=ZoomSlider.Value/100;
        ZoomLabel.Text=$"{ZoomSlider.Value:0}%";
    }
    private void SetZoom(double value){_fit=FitMode.Manual;ZoomSlider.Value=Math.Clamp(value,10,400);}
    private void Zoom_ValueChanged(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        if(!_ready)return;
        if(!_settingZoom)_fit=FitMode.Manual;
        double oldScale=Math.Max(.1,e.OldValue/100),newScale=e.NewValue/100;
        double x=(Viewport.HorizontalOffset+Viewport.ViewportWidth/2)/oldScale;
        double y=(Viewport.VerticalOffset+Viewport.ViewportHeight/2)/oldScale;
        ApplyZoom();
        if(!_settingZoom)Dispatcher.BeginInvoke(new Action(()=>{Viewport.ScrollToHorizontalOffset(x*newScale-Viewport.ViewportWidth/2);Viewport.ScrollToVerticalOffset(y*newScale-Viewport.ViewportHeight/2);}),DispatcherPriority.Loaded);
    }
    private void ZoomOut_Click(object sender,RoutedEventArgs e)=>SetZoom(ZoomSlider.Value/1.2);
    private void ZoomIn_Click(object sender,RoutedEventArgs e)=>SetZoom(ZoomSlider.Value*1.2);
    private void Actual_Click(object sender,RoutedEventArgs e)=>SetZoom(100);
    private void FitPage_Click(object sender,RoutedEventArgs e){_fit=FitMode.Page;Fit();}
    private void FitWidth_Click(object sender,RoutedEventArgs e){_fit=FitMode.Width;Fit();}
    private void Viewport_SizeChanged(object sender,SizeChangedEventArgs e)=>Fit();
    private void Viewport_MouseWheel(object sender,MouseWheelEventArgs e)
    {if(Keyboard.Modifiers==ModifierKeys.Control){SetZoom(ZoomSlider.Value*(e.Delta>0?1.2:1/1.2));e.Handled=true;}}
    private void Guides_Changed(object sender,RoutedEventArgs e)
    {if(_ready)AreaGuide.Visibility=Guides.IsChecked==true?Visibility.Visible:Visibility.Collapsed;}
    private void Page_MouseDown(object sender,MouseButtonEventArgs e)
    {_dragging=true;_dragStart=e.GetPosition(Viewport);_dragX=Viewport.HorizontalOffset;_dragY=Viewport.VerticalOffset;PageSurface.CaptureMouse();PageSurface.Cursor=Cursors.Hand;e.Handled=true;}
    private void Page_MouseMove(object sender,MouseEventArgs e)
    {if(!_dragging)return;var point=e.GetPosition(Viewport);Viewport.ScrollToHorizontalOffset(_dragX+_dragStart.X-point.X);Viewport.ScrollToVerticalOffset(_dragY+_dragStart.Y-point.Y);}
    private void Page_MouseUp(object sender,MouseButtonEventArgs e)=>PageSurface.ReleaseMouseCapture();
    private void Page_LostMouseCapture(object sender,MouseEventArgs e){_dragging=false;PageSurface.Cursor=Cursors.Arrow;}
}
