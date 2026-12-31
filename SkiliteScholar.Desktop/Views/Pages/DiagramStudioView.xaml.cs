using System.Windows.Controls;

using System.Windows;
using SkiliteScholar.Desktop.ViewModels.Pages;
using System.ComponentModel;
using System.IO;
using System.Xml.Linq;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Application.Writer;
using System.Globalization;
using System.Windows.Input;
using SkiliteScholar.Application.Abstractions.Storage;

namespace SkiliteScholar.Desktop.Views.Pages;

public partial class DiagramStudioView : UserControl
{
    private readonly IWorkspaceStorageService? _storage;
    private readonly IWorkspaceContext? _workspace;
    private readonly ICurrentUserContext? _user;
    private readonly IVisualAttachmentService? _visualAttachments;
    private readonly IApplicationPaths? _paths;
    private DiagramStudioViewModel? _observed;
    private WebView2? _svgBrowser;
    private long _previewVersion;
    private long _rasterVersion;
    private Point? _panStart;
    private double _panHorizontal, _panVertical;
    private void PreviewPanStart(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        _panStart = e.GetPosition(PreviewScroll); _panHorizontal = PreviewScroll.HorizontalOffset; _panVertical = PreviewScroll.VerticalOffset;
        PreviewScroll.CaptureMouse(); e.Handled = true;
    }
    private void PreviewPanMove(object sender, MouseEventArgs e)
    {
        if (_panStart is not { } start || e.MiddleButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(PreviewScroll);
        PreviewScroll.ScrollToHorizontalOffset(_panHorizontal + start.X - point.X);
        PreviewScroll.ScrollToVerticalOffset(_panVertical + start.Y - point.Y);
    }
    private void PreviewPanEnd(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        _panStart = null; PreviewScroll.ReleaseMouseCapture(); e.Handled = true;
    }

    public DiagramStudioView(IWorkspaceStorageService? storage = null, IWorkspaceContext? workspace = null, ICurrentUserContext? user = null,
        IVisualAttachmentService? visualAttachments = null, IApplicationPaths? paths = null)
    {
        InitializeComponent();
        _storage = storage; _workspace = workspace; _user = user;
        _visualAttachments = visualAttachments;
        _paths = paths;
        DataContextChanged += (_, _) => ObservePreview();
        Loaded += (_, _) => ObservePreview();
        Unloaded += (_, _) => { if (_observed is not null) _observed.PropertyChanged -= PreviewChanged; _observed = null; ClearSvgPreview(); };
    }

    private void ObservePreview()
    {
        if (_observed is not null) _observed.PropertyChanged -= PreviewChanged;
        _observed = DataContext as DiagramStudioViewModel;
        if (_observed is not null) _observed.PropertyChanged += PreviewChanged;
        _ = RefreshSvgPreviewAsync();
        _ = RefreshRasterPreviewAsync();
    }

    private void PreviewChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DiagramStudioViewModel.SvgPreviewPath)) _ = RefreshSvgPreviewAsync();
        if (e.PropertyName == nameof(DiagramStudioViewModel.PreviewPngPath)) _ = RefreshRasterPreviewAsync();
        if (e.PropertyName == nameof(DiagramStudioViewModel.CanvasZoomFactor) && _svgBrowser?.CoreWebView2 is not null && _observed is not null)
            _svgBrowser.ZoomFactor = Math.Clamp(_observed.CanvasZoomFactor, 0.25, 4);
    }

    private async Task RefreshRasterPreviewAsync()
    {
        var version = ++_rasterVersion; var vm = _observed; var path = vm?.PreviewPngPath;
        var workspace = _workspace?.Current; var owner = _user?.ResearcherId; var session = _user?.ActiveSessionId;
        bool Current() => version == _rasterVersion && vm == _observed && path == vm?.PreviewPngPath
            && owner == _user?.ResearcherId && session == _user?.ActiveSessionId && _user is { IsAuthenticated: true, IsLocked: false }
            && workspace?.Id == _workspace?.Current?.Id;
        if (path is null || Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase) || _storage is null || owner is null || workspace is null) return;
        try
        {
            var root = _storage.GetWorkspaceRootPath(owner.Value, workspace.Id);
            SkiliteScholar.Infrastructure.Caching.DiskCachePathValidator.ValidatePathWithinRoot(root, path);
            byte[] bytes;
            if (vm?.SelectedVisualEvidence is { } evidence)
                bytes = await VisualAssetSafety.ReadVerifiedAsync(root, new DraftVisualAttachmentDto("preview", workspace.Id,
                    evidence.OriginalFileName, evidence.MimeType, evidence.SizeBytes, 0, 0, evidence.ContentSha256,
                    evidence.RelativeWorkspacePath, evidence.FullLocalPath), CancellationToken.None);
            else
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > VisualAttachmentService.MaxImageBytes) throw new InvalidOperationException("Visual preview is missing or oversized.");
                bytes = await File.ReadAllBytesAsync(path);
            }
            if (!Current()) return;
            var bitmap = await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes);
                var image = new System.Windows.Media.Imaging.BitmapImage();
                image.BeginInit(); image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                image.StreamSource = stream; image.EndInit();
                if ((long)image.PixelWidth * image.PixelHeight > VisualRasterMetadata.MaximumPixels)
                    throw new InvalidOperationException("The decoded visual exceeds the local pixel budget.");
                image.Freeze(); return image;
            });
            if (Current()) vm!.PreviewImage = bitmap;
            if (Current() && vm?.SelectedVisualEvidence is { } visual && visual.MimeType != "image/jpeg"
                && (visual.MimeType != "image/png" || !VisualRasterMetadata.IsPdfCompatiblePng(bytes)) && _visualAttachments is not null)
            {
                var representation = await Task.Run(() =>
                {
                    using var encoded = new MemoryStream();
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    var rgba = new System.Windows.Media.Imaging.FormatConvertedBitmap(bitmap, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rgba)); encoder.Save(encoded);
                    return encoded.ToArray();
                });
                if (!Current()) return;
                await _visualAttachments.RegisterDerivedPngAsync(workspace.Id, visual.EvidenceId, representation);
                if (Current()) vm.DerivedRepresentationPrepared(visual.EvidenceId);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        { if (Current()) vm!.ValidationStatusText = "Preview unavailable: " + ex.Message + " Original retained; use an exported PNG/JPEG representation if needed."; }
    }

    private void ClearSvgPreview()
    {
        _previewVersion++; _svgBrowser?.Dispose(); _svgBrowser = null;
        SvgPreviewHost.Children.Clear(); SvgPreviewHost.Visibility = Visibility.Collapsed;
    }

    /// <summary>Passive SVG rendering only. Each preview gets a workspace-owned browser profile;
    /// scripts, native bridges, web messages, popups, navigation and external resources are blocked.</summary>
    private async Task RefreshSvgPreviewAsync()
    {
        ClearSvgPreview();
        var vm = _observed; var path = vm?.SvgPreviewPath;
        var workspace = _workspace?.Current; var owner = _user?.ResearcherId; var session = _user?.ActiveSessionId;
        var evidenceId = vm?.SelectedVisualEvidence?.EvidenceId;
        var version = _previewVersion;
        bool Current() => version == _previewVersion && vm == _observed && path == vm?.SvgPreviewPath
            && owner == _user?.ResearcherId && session == _user?.ActiveSessionId && _user is { IsAuthenticated: true, IsLocked: false }
            && workspace?.Id == _workspace?.Current?.Id;
        if (path is null || _storage is null || owner is null || workspace is null || !Current()) return;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > VisualAttachmentService.MaxImageBytes) throw new InvalidOperationException("SVG original is missing or oversized.");
            SkiliteScholar.Infrastructure.Caching.DiskCachePathValidator.ValidatePathWithinRoot(
                _storage.GetWorkspaceRootPath(owner.Value, workspace.Id), path);
            byte[] bytes;
            var workspaceRoot = _storage.GetWorkspaceRootPath(owner.Value, workspace.Id);
            if (vm?.SelectedVisualEvidence is { } originalEvidence)
                bytes = await VisualAssetSafety.ReadVerifiedAsync(workspaceRoot, new DraftVisualAttachmentDto("svg-preview", workspace.Id,
                    originalEvidence.OriginalFileName, originalEvidence.MimeType, originalEvidence.SizeBytes, 0, 0,
                    originalEvidence.ContentSha256, originalEvidence.RelativeWorkspacePath, originalEvidence.FullLocalPath), CancellationToken.None);
            else bytes = await File.ReadAllBytesAsync(path);
            var error = VisualAssetSafety.ValidateSvg(bytes);
            if (error is not null) throw new InvalidOperationException(error);
            if (!Current()) return;
            var browserCache = _paths?.CacheWebView2Directory ?? Path.Combine(workspaceRoot, "Cache", "VisualPreview");
            var profile = Path.Combine(browserCache, owner.Value.ToString("N"), workspace.Id.ToString("N"), Guid.NewGuid().ToString("N"));
            SkiliteScholar.Infrastructure.Caching.DiskCachePathValidator.ValidatePathWithinRoot(browserCache, profile);
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile);
            if (!Current()) return;
            var browser = new WebView2(); _svgBrowser = browser; SvgPreviewHost.Children.Add(browser);
            await browser.EnsureCoreWebView2Async(environment);
            if (!Current()) { browser.Dispose(); return; }
            var core = browser.CoreWebView2;
            core.Settings.IsScriptEnabled = false; core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreHostObjectsAllowed = false; core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.AreDevToolsEnabled = false; core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NavigationStarting += (_, e) => e.Cancel = e.Uri != "about:blank";
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => e.Response = environment.CreateWebResourceResponse(null, 403, "External resource blocked", "");
            using var original = new MemoryStream(bytes);
            var root = XDocument.Load(original).Root!;
            var svg = root.ToString(SaveOptions.DisableFormatting);
            var bounds = (root.Attribute("viewBox")?.Value ?? "").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            var width = 300.0; var height = 150.0;
            if (bounds.Length == 4 && double.TryParse(bounds[2], CultureInfo.InvariantCulture, out var viewWidth)
                && double.TryParse(bounds[3], CultureInfo.InvariantCulture, out var viewHeight)) { width = viewWidth; height = viewHeight; }
            else
            {
                if (double.TryParse(root.Attribute("width")?.Value, CultureInfo.InvariantCulture, out var explicitWidth)) width = explicitWidth;
                if (double.TryParse(root.Attribute("height")?.Value, CultureInfo.InvariantCulture, out var explicitHeight)) height = explicitHeight;
            }
            if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0 || width > 10_000 || height > 10_000
                || width * height > VisualRasterMetadata.MaximumPixels) throw new InvalidOperationException("SVG exceeds the local preview pixel budget.");
            browser.Width = Math.Ceiling(width); browser.Height = Math.Ceiling(height);
            browser.NavigationCompleted += async (_, e) =>
            {
                if (!e.IsSuccess || !Current() || evidenceId is null || _visualAttachments is null) return;
                try
                {
                    browser.UpdateLayout();
                    using var representation = new MemoryStream();
                    await browser.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, representation);
                    if (!Current()) return;
                    await _visualAttachments.RegisterDerivedPngAsync(workspace.Id, evidenceId.Value, representation.ToArray());
                    if (Current())
                    {
                        vm!.DerivedRepresentationPrepared(evidenceId.Value);
                        vm.ValidationStatusText = "Original SVG previewed locally. A separate PNG export representation is available; original bytes are unchanged.";
                    }
                }
                catch (Exception failure) when (failure is IOException or InvalidOperationException or System.Runtime.InteropServices.COMException)
                { if (Current()) vm!.ValidationStatusText = "SVG preview retained; compatible representation unavailable: " + failure.Message; }
                finally { if (Current()) { browser.Width = double.NaN; browser.Height = double.NaN; } }
            };
            core.NavigateToString("<!doctype html><html><head><meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'\">"
                + "<style>body{margin:0;background:white;color:black}svg{max-width:100%;height:auto;display:block;margin:auto}</style></head><body>" + svg + "</body></html>");
            SvgPreviewHost.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or WebView2RuntimeNotFoundException)
        {
            if (Current() && vm is not null) vm.ValidationStatusText = "SVG preview unavailable: " + ex.Message + " Original retained; attach an exported PNG if needed.";
        }
    }

    private void FitPreview_Click(object sender, RoutedEventArgs e)
    {
        if (_svgBrowser is not null && DataContext is DiagramStudioViewModel svgVm) { svgVm.CanvasZoomPercent = 100; return; }
        if (DataContext is not DiagramStudioViewModel vm || VisualPreview.Source is null) return;
        var width = VisualPreview.Source.Width;
        var height = VisualPreview.Source.Height;
        if (width <= 0 || height <= 0) return;
        vm.CanvasZoomPercent = Math.Clamp((int)(100 * Math.Min(
            Math.Max(1, PreviewScroll.ViewportWidth - 16) / width,
            Math.Max(1, PreviewScroll.ViewportHeight - 16) / height)), 10, 400);
    }
}
