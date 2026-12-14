using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace DesktopNook.App;

internal sealed record WindowSizePreference
{
    public bool Free {get;init;}
    public bool Locked {get;init;}
    public double Zoom {get;init;}=1;
    public double Width {get;init;}=BaseWidth;
    public double Height {get;init;}=BaseHeight;
    internal const double BaseWidth=1080,BaseHeight=620,Ratio=BaseWidth/BaseHeight;
    internal static readonly double[] Presets=[.8,1,1.25,1.5];
    internal WindowSizePreference Validated()=>this with
    {
        Zoom=Presets.Contains(Zoom)?Zoom:1,
        Width=double.IsFinite(Width)?Math.Clamp(Width,800,4096):BaseWidth,
        Height=double.IsFinite(Height)?Math.Clamp(Height,360,4096):BaseHeight
    };
    internal Size Desired=>Free?new(Width,Locked?Width/Ratio:Height):new(BaseWidth*Zoom,BaseHeight*Zoom);
}

public partial class MainWindow
{
    internal const double ContentScale=1;
    private WindowSizePreference _sizePreference=new();
    private bool _resizing;
    private Point _resizePointer;
    private Rect _resizeStart;
    internal Size PreferredWindowSize=>_sizePreference.Desired;
    internal WindowSizePreference SizePreference=>_sizePreference;

    private void InitializeSizing()
    {
        _sizePreference=App.Options.ReadWindowSize();
        Width=PreferredWindowSize.Width;Height=PreferredWindowSize.Height;
        SizeChanged+=(_,_)=>UpdateSizingLayout();
        SplitLayout.SizeChanged+=(_,_)=>UpdateSizingLayout();
        foreach(string edge in new[]{"L","R","T","B","LT","RT","LB","RB"})
        {
            var thumb=new Thumb{Tag=edge,Width=edge.Contains('L')||edge.Contains('R')?8:double.NaN,
                Height=edge.Contains('T')||edge.Contains('B')?8:double.NaN,
                HorizontalAlignment=edge.Contains('L')?HorizontalAlignment.Left:edge.Contains('R')?HorizontalAlignment.Right:HorizontalAlignment.Stretch,
                VerticalAlignment=edge.Contains('T')?VerticalAlignment.Top:edge.Contains('B')?VerticalAlignment.Bottom:VerticalAlignment.Stretch,
                Cursor=edge is "LT" or "RB"?Cursors.SizeNWSE:edge is "RT" or "LB"?Cursors.SizeNESW:edge is "L" or "R"?Cursors.SizeWE:Cursors.SizeNS,
                Background=Brushes.Transparent,ToolTip="拖动调整窗口大小"};
            // Layered windows pass native input through fully transparent corner
            // pixels. A 1/255 alpha hot area keeps the rounded corner draggable.
            var border=new FrameworkElementFactory(typeof(Border));border.SetValue(Border.BackgroundProperty,new SolidColorBrush(Color.FromArgb(1,81,115,218)));
            thumb.Template=new ControlTemplate(typeof(Thumb)){VisualTree=border};
            // Corners go last and win hit testing over the edge strips.
            thumb.DragStarted+=(_,_)=>{FinishPanelMotion();_resizing=true;_interactions++;_placementVersion++;_resizeStart=new Rect(Left,Top,ActualWidth,ActualHeight);_resizePointer=PointToScreen(Mouse.GetPosition(this));};
            thumb.DragDelta+=ResizeDelta;
            thumb.DragCompleted+=(_,e)=>
            {
                if(e.Canceled){Left=_resizeStart.Left;Top=_resizeStart.Top;Width=_resizeStart.Width;Height=_resizeStart.Height;}
                else{_sizePreference=_sizePreference with{Width=ActualWidth,Height=ActualHeight};SaveSizePreference();}
                _resizing=false;_interactions--;Place();
            };
            ResizeHandles.Children.Add(thumb);
        }
        UpdateSizingLayout();
    }
    private void SaveSizePreference()
    {
        try{App.Options.WriteWindowSize(_sizePreference);}catch(Exception){SetStatus("窗口大小已调整，但未能保存，请稍后重试。");}
    }
    internal void SelectWindowSize(double? preset=null,bool? locked=null,bool reset=false)
    {
        _shutter.InvalidateSnapshot();
        _sizePreference=reset?new():preset is double zoom?new(){Zoom=zoom}:_sizePreference with
        {Free=true,Locked=locked??_sizePreference.Locked,Width=ActualWidth>0?ActualWidth:Width,Height=ActualHeight>0?ActualHeight:Height};
        _sizePreference=_sizePreference.Validated();
        Width=PreferredWindowSize.Width;Height=PreferredWindowSize.Height;UpdateSizingLayout();SaveSizePreference();Place();
    }
    internal MenuItem WindowSizeMenu()
    {
        var menu=new MenuItem{Header="窗口大小"};
        foreach(double zoom in WindowSizePreference.Presets)
        {
            var item=Menu($"{zoom*100:0}%"+(zoom==1?"（默认）":""),()=>SelectWindowSize(zoom));
            item.IsCheckable=true;item.IsChecked=!_sizePreference.Free&&_sizePreference.Zoom==zoom;menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var free=Menu("自由调整",()=>SelectWindowSize());free.IsCheckable=true;free.IsChecked=_sizePreference.Free;menu.Items.Add(free);
        var aspect=Menu("锁定宽高比",()=>SelectWindowSize(locked:!_sizePreference.Locked),_sizePreference.Free);
        aspect.IsCheckable=true;aspect.IsChecked=_sizePreference.Locked;menu.Items.Add(aspect);
        menu.Items.Add(new Separator());menu.Items.Add(Menu("恢复默认大小",()=>SelectWindowSize(reset:true)));return menu;
    }
    private void UpdateSizingLayout()
    {
        if(Surface is null||ResizeHandles is null || WindowState == WindowState.Minimized)return;
        // Every mode changes the viewport, never the icon/text scale. Aspect lock
        // constrains the window shape only; available space controls row/column count.
        Surface.Width=Math.Max(1,(ActualWidth>0?ActualWidth:Width)/ContentScale);
        Surface.Height=Math.Max(1,(ActualHeight>0?ActualHeight:Height)/ContentScale);
        BrandSubtitle.Visibility=Surface.Width<860?Visibility.Collapsed:Visibility.Visible;
        UpdateNotesColumns();
        UpdateIconColumns();
        ResizeHandles.Visibility=_sizePreference.Free?Visibility.Visible:Visibility.Collapsed;
        ResizeHint.Visibility=ResizeHandles.Visibility;
        if(LastMenu?.IsOpen==true)MenuLayout.Adapt(LastMenu,this);
    }
    private void UpdateIconColumns()
    {
        IconColumns=Math.Clamp((int)Math.Floor((LauncherColumn.Width.Value-40)/112d),3,30);
        foreach(var panel in FindVisualChildren<UniformGrid>(Icons))panel.Columns=IconColumns;
    }
    internal int IconColumns {get;private set;}=5;
    private void ResizeDelta(object sender,DragDeltaEventArgs e)
    {
        var point=PointToScreen(Mouse.GetPosition(this));var dpi=VisualTreeHelper.GetDpi(this);
        double dx=(point.X-_resizePointer.X)/dpi.DpiScaleX,dy=(point.Y-_resizePointer.Y)/dpi.DpiScaleY;
        var rect=CalculateResize(_resizeStart,(string)((Thumb)sender).Tag,dx,dy,_sizePreference.Locked,TaskbarPlacement.WorkArea(this));
        Left=rect.Left;Top=rect.Top;Width=rect.Width;Height=rect.Height;
    }
    internal static Rect CalculateResize(Rect start,string edge,double dx,double dy,bool locked,Rect work)
    {
        double width=start.Width+(edge.Contains('L')?-dx:edge.Contains('R')?dx:0);
        double height=start.Height+(edge.Contains('T')?-dy:edge.Contains('B')?dy:0);
        double maxWidth=work.Width*.92,maxHeight=work.Height*.92;
        double minWidth=Math.Min(800,maxWidth),minHeight=Math.Min(360,maxHeight);
        if(locked)
        {
            if(edge is "T" or "B"||(edge.Length==2&&Math.Abs(dy*WindowSizePreference.Ratio)>Math.Abs(dx)))width=height*WindowSizePreference.Ratio;
            double maximum=Math.Min(maxWidth,maxHeight*WindowSizePreference.Ratio);
            width=Math.Clamp(width,Math.Min(minWidth,maximum),maximum);height=width/WindowSizePreference.Ratio;
        }
        else{width=Math.Clamp(width,minWidth,maxWidth);height=Math.Clamp(height,minHeight,maxHeight);}
        double left=edge.Contains('L')?start.Right-width:start.Left,top=edge.Contains('T')?start.Bottom-height:start.Top;
        left=Math.Clamp(left,work.Left,work.Right-width);top=Math.Clamp(top,work.Top,work.Bottom-height);
        return new Rect(left,top,width,height);
    }
}
