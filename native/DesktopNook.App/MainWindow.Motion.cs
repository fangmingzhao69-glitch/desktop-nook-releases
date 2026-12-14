using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace DesktopNook.App;

public partial class MainWindow
{
    private ShutterMotion _shutter=null!;
    private PanelPresentation _presentation = null!;
    internal bool PresentationPending => _presentation.Pending;
    internal bool PresentationMasked => _presentation.Masked;
    private bool _hidePending,_committingHide;
    private int _hideRevision;
    private readonly System.Windows.Threading.DispatcherTimer _idleRelease=new(){Interval=TimeSpan.FromSeconds(5)};
    private HwndSource? _suspendedSource;
    private System.Windows.Media.Visual? _suspendedRoot;
    private RenderMode _awakeRenderMode;
    internal bool ContentParked=>_suspendedSource is not null;
    private void EnsurePanelContent()
    {
        if(_suspendedSource is null)return;
        var source=_suspendedSource;var root=_suspendedRoot;_suspendedSource=null;_suspendedRoot=null;
        Opacity=0; // Mask native reentrant paints until the shutter is ready.
        if(source.CompositionTarget is HwndTarget target)target.RenderMode=_awakeRenderMode;
        source.RootVisual=root;_shutter.InvalidateSnapshot();
    }
    internal ShutterMotion PanelMotion=>_shutter;
    private void InitializePanelMotion()
    {
        _presentation = new PanelPresentation(this);
        _shutter=new(Surface,ShutterOverlay, PanelEffectRegions) { Style = App.Options.PanelStyle };
        IconsScroll.ScrollChanged+=(_,e)=>{if(e.VerticalChange!=0||e.HorizontalChange!=0)_shutter.InvalidateSnapshot();};
        Surface.MouseEnter+=(_,_)=>{if(!_shutter.Active&&!_hidePending&&WindowState==WindowState.Normal)_shutter.InvalidateSnapshot();};
        Surface.MouseLeave+=(_,_)=>{if(!_shutter.Active&&!_hidePending&&WindowState==WindowState.Normal)_shutter.InvalidateSnapshot();};
        PreviewKeyDown+=(_,_)=>_shutter.InvalidateSnapshot();
        SourceInitialized+=(_,_)=>HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(MotionWindowMessage);
        UiMotion.ModeChanged+=OnMotionModeChanged;
        LocationChanged += (_, _) => RememberPanelLocation();
        ContentRendered += (_, _) => RememberPanelLocation();
        Closed += (_, _) => _launcherFrame?.Dispose();
        _standbyTimer.Tick += EnterStandby;
        _quietPanel.Tick += EnterStandby;
        PreviewMouseDown += (_, _) => RestartQuietInterval();
        PreviewMouseWheel += (_, _) => RestartQuietInterval();
        PreviewKeyDown += (_, _) => RestartQuietInterval();
        Closed += (_, _) => _quietPanel.Stop();
        Closed += (_, _) => _standbyTimer.Stop();
        _idleRelease.Tick+=(_,_)=>ReleaseIdleResources();
        Closed+=(_,_)=>{_presentation.Dispose();_idleRelease.Stop();UiMotion.ModeChanged-=OnMotionModeChanged;_shutter.Stop();_shutter.ReleaseBuffer();};
        PreviewMouseDown+=(_,e)=>{if(_shutter.Active){FinishPanelMotion();e.Handled=true;}};
    }
    private (Rect[] Sections, Rect[] Icons) PanelEffectRegions(PanelEffect effect)
    {
        double width = Surface.ActualWidth;
        double height = Surface.ActualHeight;
        if (effect is PanelEffect.Relay or PanelEffect.Split)
        {
            var layout = SplitLayout.TranslatePoint(new Point(), Surface);
            double top = Math.Clamp(layout.Y + SplitLayout.RowDefinitions[2].Offset, 0, height);
            double bottom = Math.Clamp(layout.Y + SplitLayout.RowDefinitions[3].Offset, top, height);
            return ([new Rect(0, 0, width, top), new Rect(0, top, width, bottom - top),
                new Rect(0, bottom, width, height - bottom)], []);
        }
        if (effect is not (PanelEffect.Scatter or PanelEffect.Wave or PanelEffect.Radial)) return ([], []);

        FrameworkElement viewport = FindVisualChildren<ScrollContentPresenter>(IconsScroll).FirstOrDefault()
            ?? (FrameworkElement)IconsScroll;
        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(Surface).TransformBounds(new Rect(element.RenderSize));
        var visible = Rect.Intersect(Bounds(viewport), new Rect(0, 0, width, height));
        return ([], FindVisualChildren<Button>(Icons).Where(button => button.IsVisible)
            .Select(button => Rect.Intersect(Bounds(button), visible))
            .Where(bounds => !bounds.IsEmpty && bounds.Width >= 2 && bounds.Height >= 2).ToArray());
    }

    internal void SelectPanelEffect(PanelEffect effect)
    {
        App.Options.PanelStyle = effect;
        _shutter.Style = effect;
    }
    private IntPtr MotionWindowMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(message is 0x7e or 0x2e0 or 0x1a)TaskbarPlacement.Invalidate();
        if(message==0x112&&(wParam.ToInt64()&0xfff0)==0xf120&&WindowState==WindowState.Minimized)_presentation.Mask();
        if(message==0x18&&wParam!=IntPtr.Zero&&WindowState==WindowState.Minimized)_presentation.Mask();
        if(message==0x112&&(wParam.ToInt64()&0xfff0)==0xf020&&!_committingHide&&!_allowExit&&UiMotion.Enabled)
        {handled=true;TogglePanel();}
        return IntPtr.Zero;
    }
    internal void FinishPanelMotion(){_hidePending=false;_hideRevision++;_shutter.Stop();if(WindowState==WindowState.Minimized)_presentation.Cancel(true);}
    private void OpenPanelMotion()
    {
        _standbyTimer.Stop();
        RestartQuietInterval();
        _launcherFrame?.Dispose();
        _launcherFrame = null;
        _idleRelease.Stop();EnsurePanelContent();RestoreNotesVisuals();UpdateSizingLayout();UpdateLayout();
        bool continuing = _hidePending && _shutter.Active && Opacity > 0;
        _hidePending=false;_hideRevision++;
        void Start(bool animate)
        {
            if (WindowState == WindowState.Minimized) return;
            foreach(var icon in FindVisualChildren<ShellIcon>(Icons)){icon.Resume();icon.PrimeForReveal(this);}
            if(animate && !StandbyHost.HasCover)_shutter.Play(true);else _shutter.Stop();
            RememberPanelLocation();
            Opacity=1;
        }
        if(continuing)Start(true);else _presentation.Queue(Start);
    }
    private void ScheduleIdleRelease()
    {
        _quietPanel.Stop();
        foreach(var icon in FindVisualChildren<ShellIcon>(Icons))icon.Pause();
        _idleRelease.Stop();_idleRelease.Start();
    }
    internal void ReleaseIdleResources()
    {
        if(WindowState!=WindowState.Minimized){_idleRelease.Stop();return;}
        if(_dragging||_interactions>0||_menus>0||_onlineBusy)return;
        _idleRelease.Stop();
        PrepareLauncherFrame();
        foreach (var icon in FindVisualChildren<ShellIcon>(Icons)) icon.Pause();
        ParkNotesVisuals();_shutter.ReleaseBuffer();ShellIntegration.TrimIdleIcons();
        if(LastMenu?.IsOpen!=true)LastMenu=null;
        // Detach the root from the native render target, retaining logical state
        // and the HWND used by the taskbar. No working-set manipulation.
        if(_suspendedSource is null&&HwndSource.FromHwnd(new WindowInteropHelper(this).Handle) is HwndSource source&&source.RootVisual is not null)
        {_suspendedSource=source;_suspendedRoot=source.RootVisual;source.RootVisual=null;if(source.CompositionTarget is HwndTarget target){_awakeRenderMode=target.RenderMode;target.RenderMode=RenderMode.SoftwareOnly;}}
        if (ContentParked) ScheduleStandby();
    }
    internal void BeginHidePanel()
    {
        if(_hidePending||WindowState==WindowState.Minimized||_dragging||_interactions>0)return;
        if(!FlushNotes())return;
        if(_presentation.Pending){_presentation.Cancel(false);CommitPanelHide();return;}
        UiMotion.CancelAll();_hidePending=true;int revision=++_hideRevision;
        _shutter.Play(false,()=>{if(_hidePending&&revision==_hideRevision)CommitPanelHide();});
    }
    private void CommitPanelHide()
    {
        _hidePending=false;_hideRevision++;_shutter.Stop();_committingHide=true;
        try{WindowState=WindowState.Minimized;}finally{_committingHide=false;}
    }
    private void OnMotionModeChanged()
    {
        if(UiMotion.Enabled)return;
        if(_hidePending)CommitPanelHide();else FinishPanelMotion();
        _shutter.ReleaseBuffer();
    }
}
