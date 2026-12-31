using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Infrastructure.Writer;

namespace SkiliteScholar.Desktop.Services;

/// <summary>Deterministic WPF raster conversion for export compatibility. The original and its
/// hash are retained; SVG uses the separately restricted browser preview rather than reconstruction.</summary>
public static class VisualRepresentationPreparation
{
    public static async Task<bool> EnsureRasterRepresentationAsync(IVisualAttachmentService service, Guid workspace,
        Guid evidenceId, string workspaceRoot, DraftVisualAttachmentDto asset, CancellationToken ct = default)
    {
        var bytes = await VisualAssetSafety.ReadVerifiedAsync(workspaceRoot, asset, ct);
        if (asset.MimeType is "image/jpeg" or "image/svg+xml" || asset.MimeType == "image/png" && VisualRasterMetadata.IsPdfCompatiblePng(bytes)) return false;
        var png = await Task.Run(() =>
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream; image.EndInit();
            if ((long)image.PixelWidth * image.PixelHeight > VisualRasterMetadata.MaximumPixels)
                throw new InvalidOperationException("Decoded image exceeds the local pixel budget.");
            var rgba = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            using var output = new MemoryStream(); var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rgba)); encoder.Save(output); return output.ToArray();
        }, ct);
        await service.RegisterDerivedPngAsync(workspace, evidenceId, png, ct);
        return true;
    }
}
