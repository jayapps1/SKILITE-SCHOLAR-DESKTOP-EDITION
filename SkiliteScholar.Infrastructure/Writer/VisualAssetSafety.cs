using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Infrastructure.Caching;

namespace SkiliteScholar.Infrastructure.Writer;

/// <summary>
/// Validates imported originals without rewriting their bytes. SVG is passive local artwork:
/// DTDs, active elements, foreign namespaces and external resources are rejected across the whole file.
/// </summary>
public static partial class VisualAssetSafety
{
    /// <summary>External file selection does not authorize copying another managed workspace's asset.</summary>
    public static void RejectForeignManagedImport(string workspaceRoot, string sourcePath)
    {
        var managedRoot = Directory.GetParent(Path.TrimEndingDirectorySeparator(workspaceRoot))?.Parent?.FullName;
        var source = Path.GetFullPath(sourcePath);
        // A drive root retains its trailing separator; walk ancestors directly rather than
        // passing it to a validator intended for strictly nested cache directories.
        for (string? ancestor = source; ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
            if (DiskCachePathValidator.IsReparsePoint(ancestor))
                throw new UnauthorizedAccessException("Import the original file rather than a symbolic link or junction.");
        if (managedRoot is not null && source.StartsWith(managedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            DiskCachePathValidator.ValidatePathWithinRoot(workspaceRoot, source);
        if (DiskCachePathValidator.IsReparsePoint(source)) throw new UnauthorizedAccessException("Import the original file rather than a symbolic link.");
    }
    private static readonly HashSet<string> PassiveSvgElements = new(StringComparer.Ordinal)
    {
        "svg", "g", "defs", "title", "desc", "metadata", "path", "rect", "circle", "ellipse",
        "line", "polyline", "polygon", "text", "tspan", "textPath", "use", "symbol", "marker",
        "clipPath", "mask", "pattern", "linearGradient", "radialGradient", "stop", "style"
    };

    [GeneratedRegex(@"url\s*\(\s*['"" ]*(?!#)|@import|@font-face|expression\s*\(|javascript\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex ExternalCss();

    /// <summary>Returns a reviewable error, never a sanitized substitute for the original.</summary>
    public static string? ValidateSvg(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = VisualAttachmentService.MaxImageBytes,
                MaxCharactersFromEntities = 0
            });
            var doc = XDocument.Load(reader);
            if (doc.Root?.Name.LocalName != "svg") return "SVG requires a valid svg root element.";
            var count = 0;
            foreach (var node in doc.Root.DescendantsAndSelf())
            {
                if (++count > 50_000 || node.Ancestors().Take(65).Count() > 64)
                    return "SVG exceeds the local complexity limit.";
                if (!PassiveSvgElements.Contains(node.Name.LocalName)
                    || node.Name.NamespaceName is not ("" or "http://www.w3.org/2000/svg"))
                    return "SVG contains scripts, unsupported active or foreign content. Export a passive SVG or PNG.";
                foreach (var attr in node.Attributes().Where(a => !a.IsNamespaceDeclaration))
                {
                    var name = attr.Name.LocalName;
                    var value = attr.Value.Trim();
                    if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("base", StringComparison.OrdinalIgnoreCase)
                        || (name.Equals("href", StringComparison.OrdinalIgnoreCase) && !value.StartsWith('#'))
                        || ExternalCss().IsMatch(value) || name == "style" && (value.Contains('\\') || value.Contains('@')))
                        return "SVG rejected: scripts, event handlers and external resources are not permitted.";
                }
                if (node.Name.LocalName == "style" && (ExternalCss().IsMatch(node.Value) || node.Value.Contains('\\') || node.Value.Contains('@')))
                    return "SVG rejected: external CSS resources are not permitted.";
            }
            if (doc.DescendantNodes().OfType<XProcessingInstruction>().Any())
                return "SVG processing instructions are not permitted.";
            return null;
        }
        catch (XmlException) { return "SVG is malformed or contains a prohibited DTD/entity declaration."; }
    }

    /// <summary>
    /// Resolve only the declared managed asset; verify its actual bytes before persistence or transmission.
    /// A matching WorkspaceId on a caller-supplied DTO does not authorize an arbitrary local file.
    /// </summary>
    public static async Task<byte[]> ReadVerifiedAsync(string workspaceRoot, DraftVisualAttachmentDto asset, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(asset.RelativeWorkspacePath) || Path.IsPathRooted(asset.RelativeWorkspacePath))
            throw new UnauthorizedAccessException("A managed relative visual path is required.");
        var path = DiskCachePathValidator.ValidatePathWithinRoot(workspaceRoot, Path.Combine(workspaceRoot, asset.RelativeWorkspacePath));
        if (!string.Equals(path, Path.GetFullPath(asset.FullLocalPath), StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Visual path does not match its managed workspace asset.");
        var info = new FileInfo(path);
        if (!info.Exists || info.Length == 0 || info.Length > VisualAttachmentService.MaxImageBytes || info.Length != asset.SizeBytes)
            throw new InvalidOperationException("Visual original is missing or its size changed. Reattach and review the original.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var bytes = new byte[checked((int)info.Length)];
        await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), asset.ContentSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Visual original hash changed. Reattach and review the original.");
        var inspected = VisualAttachmentService.InspectImageHeader(bytes, asset.FileName);
        if (!inspected.Ok || inspected.Mime != asset.MimeType || inspected.W > VisualAttachmentService.MaxImageDimensionPx
            || inspected.H > VisualAttachmentService.MaxImageDimensionPx || (long)inspected.W * inspected.H > VisualRasterMetadata.MaximumPixels)
            throw new InvalidOperationException(inspected.Error ?? "Visual type or dimensions no longer match the approved asset.");
        return bytes;
    }
}
