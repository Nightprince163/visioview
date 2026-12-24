using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using VisioView.Core;
using VisioView.Core.Model;

namespace VisioView;

public partial class MainWindow : Window
{
    private Scene? _scene;
    private int _currentPage = 0;
    private string _sourcePath = "";
    private double _zoom = 1.0;       // 1 = 实际大小（1 英寸 = 96px）
    private double _tx = 0, _ty = 0;

    private bool _panning;
    private Point _panStart;
    private double _tx0, _ty0;

    // 背景网格（默认关闭）
    private bool _showGrid;
    private Canvas? _pageCanvas;
    private System.Windows.Shapes.Path? _gridPath;       // 细网格（很淡）
    private System.Windows.Shapes.Path? _gridMajorPath;  // 主干线（稍深，每 5 格一条）
    private double _gridStep = -1;
    private const int GridMajorEvery = 5;
    private const double GridMinPx = 9;    // 屏幕上细网格最小间距（像素），低于此值就换更大精度
    private static readonly double[] GridStepsInch =
        { 0.01, 0.02, 0.05, 0.1, 0.125, 0.2, 0.25, 0.5, 1, 2, 5, 10, 20, 50, 100 };

    public MainWindow()
    {
        InitializeComponent();
        InitializeAnnotations();
        Viewport.MouseWheel += Viewport_MouseWheel;
        Viewport.MouseLeftButtonDown += Viewport_MouseLeftButtonDown;
        Viewport.MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle) Viewport_MouseMiddleButtonDown(this, e);
        };
        Viewport.MouseMove += Viewport_MouseMove;
        Viewport.MouseLeftButtonUp += Viewport_MouseLeftButtonUp;
        Viewport.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) EndPan(); };
        Viewport.MouseLeave += (_, _) => { if (_panning) EndPan(); };
        PreviewKeyUp += (_, e) => { if (e.Key == Key.Space) UpdateViewportCursor(); };
        Deactivated += (_, _) => { CancelAnnotationDraft(); EndPan(); };

        // Ctrl+E 导出图片（InputGestureText 只负责显示，实际按键在这里接）
        PreviewKeyDown += (_, e) =>
        {
            if (HandleAnnotationKeyDown(e)) return;
            if (e.Key == Key.E && Keyboard.Modifiers == ModifierKeys.Control)
            {
                Export_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
        };

        UpdateChecker.CleanupOld();   // 清掉上次升级残留的 .old 文件
        Loaded += OnWindowLoaded;
    }

    // ---------------- 在线升级 ----------------

    private UpdateInfo? _pendingUpdate;

    /// <summary>启动后延迟几秒静默查一次，失败绝不打扰用户。</summary>
    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            await CheckUpdateAsync(manual: false);
        }
        catch { /* 网络不可用、被墙、超时都静默忽略 */ }
    }

    private void CheckUpdate_Click(object sender, RoutedEventArgs e)
        => _ = CheckUpdateAsync(manual: true);

    private void UpdateLink_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate != null) _ = CheckUpdateAsync(manual: true);
    }

    private async Task CheckUpdateAsync(bool manual)
    {
        if (manual) StatusText.Text = "正在检查更新…";

        try
        {
            var info = await UpdateChecker.CheckAsync();

            if (info == null)
            {
                if (manual) MessageBox.Show("更新源返回的内容无法解析，请稍后再试。", "检查更新",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!UpdateChecker.IsNewer(info.Version))
            {
                UpdateLink.Visibility = Visibility.Collapsed;
                _pendingUpdate = null;
                if (manual)
                    MessageBox.Show($"当前已是最新版本（{UpdateChecker.CurrentVersion}）。", "检查更新",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _pendingUpdate = info;
            UpdateLinkRun.Text = $"发现新版本 {info.Version}，点此升级";
            UpdateLink.Visibility = Visibility.Visible;

            if (!manual) return;   // 后台检查只挂提示，不弹窗

            var notes = string.IsNullOrWhiteSpace(info.Notes) ? "" : Trim(info.Notes!, 400) + "\n\n";
            var r = MessageBox.Show(
                $"发现新版本 {info.Version}（当前 {UpdateChecker.CurrentVersion}）。\n\n{notes}" +
                "是否立即下载并升级？升级完成后程序会自动重启。",
                "发现新版本", MessageBoxButton.YesNo, MessageBoxImage.Information);

            if (r == MessageBoxResult.Yes) await RunUpdateAsync(info);
        }
        catch (Exception ex)
        {
            if (manual)
                MessageBox.Show($"检查更新失败：\n{ex.Message}\n\n" +
                                "常见原因是网络无法访问 github.com，可稍后重试。",
                    "检查更新", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task RunUpdateAsync(UpdateInfo info)
    {
        var win = new UpdateWindow(info) { Owner = this };
        win.ShowDialog();

        if (string.IsNullOrEmpty(win.DownloadedPath)) return;   // 取消或失败

        // 重启后把当前打开的文件一并带上，用户不必再找一遍
        if (!UpdateChecker.Apply(win.DownloadedPath, _sourcePath, out var err))
        {
            MessageBox.Show($"升级失败：\n{err}", "更新失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        Application.Current.Shutdown();
    }

    private static string Trim(string s, int max)
        => s.Length <= max ? s : s[..max].TrimEnd() + "…";

    // ---------------- 文件加载 ----------------

    public void LoadFile(string path)
    {
        try
        {
            _scene = VsdxParser.Parse(path);
            if (_scene.Pages.Count == 0)
            {
                MessageBox.Show("未能从文件中解析出任何页面。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            ResetAnnotations();
            PageCombo.ItemsSource = _scene.Pages;
            PageCombo.SelectedIndex = 0;
            _currentPage = 0;
            _sourcePath = path;
            RenderPage();
            // 标题：未打开文件时为 "VisioView"，打开后为 "文件名 - VisioView"
            var fileName = System.IO.Path.GetFileName(path);
            Title = string.IsNullOrEmpty(fileName) ? "VisioView" : $"{fileName} - VisioView";
            StatusText.Text = $"已打开：{fileName}（{_scene.Pages.Count} 页）";
        }
        catch (System.Exception ex)
        {
            MessageBox.Show($"打开失败：\n{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RenderPage()
    {
        if (_scene == null) return;
        var page = _scene.Pages[_currentPage];
        SceneCanvas.Children.Clear();
        var cv = WpfRenderer.Build(page);
        // 网格层放在页面最底层（白色背景之上、内容之下）
        _gridPath = NewGridPath(Color.FromRgb(0xF0, 0xF0, 0xF0));
        _gridMajorPath = NewGridPath(Color.FromRgb(0xE2, 0xE2, 0xE2));
        _gridStep = -1;
        cv.Children.Insert(0, _gridMajorPath);
        cv.Children.Insert(0, _gridPath);
        _pageCanvas = cv;
        SceneCanvas.Children.Add(cv);
        PrepareAnnotationsForPage(page);
        Fit();
    }

    private static System.Windows.Shapes.Path NewGridPath(Color color) => new()
    {
        Stroke = new SolidColorBrush(color),
        IsHitTestVisible = false,
        SnapsToDevicePixels = true,
        Visibility = Visibility.Collapsed,
    };

    private void UpdateGrid()
    {
        if (_gridPath == null || _gridMajorPath == null || _pageCanvas == null || _scene == null) return;
        if (!_showGrid)
        {
            _gridPath.Visibility = Visibility.Collapsed;
            _gridMajorPath.Visibility = Visibility.Collapsed;
            return;
        }

        var page = _scene.Pages[_currentPage];
        double pxPerInch = 96 * _zoom;

        // 根据当前缩放挑选合适的网格精度，保证屏幕上网格不会过密
        double step = GridStepsInch[^1];
        foreach (var s in GridStepsInch)
        {
            if (s * pxPerInch >= GridMinPx) { step = s; break; }
        }

        if (step != _gridStep)
        {
            var minor = new StreamGeometry();
            var major = new StreamGeometry();
            using (var cm = minor.Open())
            using (var cM = major.Open())
            {
                double w = page.Width, h = page.Height;
                int i = 0;
                for (double x = 0; x <= w + 1e-9; x += step, i++)
                {
                    double xx = Math.Min(x, w);
                    var ctx = i % GridMajorEvery == 0 ? cM : cm;
                    ctx.BeginFigure(new Point(xx, 0), false, false);
                    ctx.LineTo(new Point(xx, h), true, false);
                }
                i = 0;
                for (double y = 0; y <= h + 1e-9; y += step, i++)
                {
                    double yy = Math.Min(y, h);
                    var ctx = i % GridMajorEvery == 0 ? cM : cm;
                    ctx.BeginFigure(new Point(0, yy), false, false);
                    ctx.LineTo(new Point(w, yy), true, false);
                }
            }
            minor.Freeze();
            major.Freeze();
            _gridPath.Data = minor;
            _gridMajorPath.Data = major;
            _gridStep = step;
        }

        // 线宽换算成 1 设备像素，不随缩放变粗变细
        double thickness = Math.Max(1.0 / pxPerInch, 0.0001);
        _gridPath.StrokeThickness = thickness;
        _gridMajorPath.StrokeThickness = thickness;
        _gridPath.Visibility = Visibility.Visible;
        _gridMajorPath.Visibility = Visibility.Visible;
    }

    private void ShowGrid_Changed(object sender, RoutedEventArgs e)
    {
        _showGrid = ShowGridCheck.IsChecked == true;
        UpdateGrid();
    }

    // ---------------- 视图变换 ----------------

    private void ApplyTransform()
    {
        double s = 96 * _zoom;
        ScaleT.ScaleX = s;
        ScaleT.ScaleY = s;
        TransT.X = _tx;
        TransT.Y = _ty;
        ZoomLabel.Text = $"{Math.Round(_zoom * 100)}%";
        if (_scene != null)
        {
            var p = _scene.Pages[_currentPage];
            InfoLabel.Text = $"页面 {_currentPage + 1}/{_scene.Pages.Count}  ·  {p.Width:0.##} × {p.Height:0.##} in";
        }
        UpdateGrid();
    }

    private void Fit()
    {
        if (_scene == null) return;
        var p = _scene.Pages[_currentPage];
        double vw = Viewport.ActualWidth, vh = Viewport.ActualHeight;
        if (vw <= 0 || vh <= 0) { vw = 1000; vh = 700; }
        double z = Math.Min(vw / (p.Width * 96), vh / (p.Height * 96)) * 0.96;
        z = Math.Max(0.02, Math.Min(z, 50));
        _zoom = z;
        // 居中
        _tx = (vw - p.Width * 96 * z) / 2;
        _ty = (vh - p.Height * 96 * z) / 2;
        ApplyTransform();
    }

    private void ActualSize()
    {
        if (_scene == null) return;
        var p = _scene.Pages[_currentPage];
        _zoom = 1.0;
        double vw = Viewport.ActualWidth, vh = Viewport.ActualHeight;
        _tx = (vw - p.Width * 96) / 2;
        _ty = (vh - p.Height * 96) / 2;
        ApplyTransform();
    }

    private void ZoomAround(Point center, double newZoom)
    {
        newZoom = Math.Max(0.02, Math.Min(newZoom, 50));
        double oldZ = _zoom;
        double lx = (center.X - _tx) / (96 * oldZ);
        double ly = (center.Y - _ty) / (96 * oldZ);
        _zoom = newZoom;
        _tx = center.X - 96 * newZoom * lx;
        _ty = center.Y - 96 * newZoom * ly;
        ApplyTransform();
    }

    // ---------------- 鼠标交互 ----------------

    private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_scene == null) return;
        var p = e.GetPosition(Viewport);
        ZoomAround(p, _zoom * (e.Delta > 0 ? 1.1 : 1 / 1.1));
        e.Handled = true;
    }

    private void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_scene == null || TryBeginAnnotation(e)) return;
        _panning = true;
        _panStart = e.GetPosition(Viewport);
        _tx0 = _tx; _ty0 = _ty;
        Viewport.CaptureMouse();
        Viewport.Cursor = Cursors.Hand;
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (MoveAnnotation(e) || !_panning) return;
        var p = e.GetPosition(Viewport);
        _tx = _tx0 + (p.X - _panStart.X);
        _ty = _ty0 + (p.Y - _panStart.Y);
        ApplyTransform();
    }

    private void Viewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!FinishAnnotation(e)) EndPan();
    }

    private void EndPan()
    {
        if (!_panning) return;
        _panning = false;
        if (Viewport.IsMouseCaptured) Viewport.ReleaseMouseCapture();
        UpdateViewportCursor();
    }

    // ---------------- 菜单 / 工具栏 ----------------

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Visio 文件 (*.vsdx)|*.vsdx|所有文件 (*.*)|*.*",
            Title = "打开 Visio 文件",
        };
        if (dlg.ShowDialog() == true) LoadFile(dlg.FileName);
    }

    // ---------------- 导出图片 ----------------

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_scene == null)
        {
            MessageBox.Show("请先打开一个 .vsdx 文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var page = _scene.Pages[_currentPage];

        Canvas arranged;
        try
        {
            arranged = ImageExporter.BuildArranged(page);
        }
        catch (System.Exception ex)
        {
            MessageBox.Show($"准备导出时出错：\n{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var annotations = GetCurrentAnnotations();
        var dlg = new ExportDialog(page, arranged, annotations) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        bool isPng = dlg.Format == ExportFormat.Png;
        var sfd = new SaveFileDialog
        {
            Title = "导出图片",
            Filter = isPng ? "PNG 图片 (*.png)|*.png" : "JPEG 图片 (*.jpg;*.jpeg)|*.jpg;*.jpeg",
            DefaultExt = isPng ? ".png" : ".jpg",
            AddExtension = true,
            FileName = DefaultImageName(isPng),
        };
        if (sfd.ShowDialog() != true) return;

        var includedAnnotations = dlg.IncludeAnnotations ? annotations : null;
        var (w, h) = ImageExporter.PredictSize(page, dlg.Range, dlg.Scale, arranged, includedAnnotations);
        try
        {
            ImageExporter.Export(page, arranged, sfd.FileName, dlg.Format, dlg.Range, dlg.Scale,
                dlg.Transparent, includedAnnotations);
            StatusText.Text = $"已导出：{System.IO.Path.GetFileName(sfd.FileName)}（{w} × {h} px）";

            if (MessageBox.Show($"已导出到：\n{sfd.FileName}\n\n尺寸 {w} × {h} px。是否打开所在文件夹？",
                    "导出完成", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            {
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{sfd.FileName}\"");
            }
        }
        catch (System.Exception ex)
        {
            MessageBox.Show($"导出失败：\n{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string DefaultImageName(bool isPng)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(_sourcePath);
        if (string.IsNullOrEmpty(name)) name = "VisioView";
        if (_scene != null && _scene.Pages.Count > 1) name += $"_P{_currentPage + 1}";

        // 文件名里不能出现 \ / : * ? " < > | 这些字符
        foreach (var c in System.IO.Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');

        return name + (isPng ? ".png" : ".jpg");
    }

    private void Register_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            FileAssociation.Register();
            MessageBox.Show("已注册 .vsdx 文件关联（当前用户）。\n现在可以双击 .vsdx 文件直接用本程序打开。",
                "完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (System.Exception ex)
        {
            MessageBox.Show($"注册失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        UpdateRegisterMenuState();
    }

    private void Unregister_Click(object sender, RoutedEventArgs e)
    {
        FileAssociation.Unregister();
        MessageBox.Show("已取消 .vsdx 文件关联。", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
        UpdateRegisterMenuState();
    }

    private void UpdateRegisterMenuState()
    {
        // 关联状态以弹窗反馈为准（HKCU 注册无需管理员）
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void About_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            $"VisioView {UpdateChecker.CurrentVersion} — .vsdx 查看器\n\n" +
            "· 双击 .vsdx 直接打开（需先「设为默认打开程序」）\n" +
            "· 滚轮缩放，拖拽平移，工具栏可适应窗口 / 实际大小\n" +
            "· 支持多页切换、形状/连线/文本渲染\n" +
            "· 可导出 PNG / JPEG（Ctrl+E），支持整页或仅内容区域\n" +
            "· 在线升级：帮助 → 检查更新", "关于 VisioView",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Fit_Click(object sender, RoutedEventArgs e) => Fit();
    private void Actual_Click(object sender, RoutedEventArgs e) => ActualSize();
    private void ZoomIn_Click(object sender, RoutedEventArgs e)
        => ZoomAround(new Point(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2), _zoom * 1.2);
    private void ZoomOut_Click(object sender, RoutedEventArgs e)
        => ZoomAround(new Point(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2), _zoom / 1.2);

    private void PageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PageCombo.SelectedIndex >= 0 && _scene != null)
        {
            _currentPage = PageCombo.SelectedIndex;
            RenderPage();
        }
    }

    // ---------------- 拖放 ----------------

    private void Viewport_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Viewport_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            if (files[0].EndsWith(".vsdx", System.StringComparison.OrdinalIgnoreCase))
                LoadFile(files[0]);
        }
    }
}
