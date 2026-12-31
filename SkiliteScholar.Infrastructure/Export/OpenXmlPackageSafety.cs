using System.IO.Compression;
using System.Xml;

namespace SkiliteScholar.Infrastructure.Export;

/// <summary>Bounded passive-package inspection shared by template import and editable manuscript reimport.</summary>
internal static class OpenXmlPackageSafety
{
    internal static void Validate(ZipArchive archive, CancellationToken ct, long maximumBytes = 100L * 1024 * 1024)
    {
        if (archive.Entries.Count > 5000) throw new InvalidDataException("The Word package contains too many archive entries.");
        long actualBytes = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var buffer = new byte[8192];
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var path = entry.FullName.Replace('\\', '/');
            if (!names.Add(path) || path.Contains(':') || path.StartsWith('/') ||
                path.Split('/').Any(p => p == "..") || path.Contains("/embeddings/", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("activeX/", StringComparison.OrdinalIgnoreCase) || path.Contains("vbaProject", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The Word package contains duplicate, unsafe or executable embedded content.");
            using (var stream = entry.Open())
            {
                int count;
                while ((count = stream.Read(buffer)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    actualBytes += count;
                    if (actualBytes > maximumBytes) throw new InvalidDataException("The Word package exceeds the expanded content safety limit.");
                }
            }
            if (!path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var stream = entry.Open();
                using var xml = XmlReader.Create(stream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                    MaxCharactersInDocument = maximumBytes, MaxCharactersFromEntities = 0
                });
                var nodes = 0;
                while (xml.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    if (++nodes > 1_000_000 || xml.Depth > 128 || xml.AttributeCount > 128)
                        throw new InvalidDataException("The Word package XML exceeds the structural complexity limit.");
                    if (path.EndsWith(".rels", StringComparison.OrdinalIgnoreCase) && xml.NodeType == XmlNodeType.Element && xml.LocalName == "Relationship" &&
                        string.Equals(xml.GetAttribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase))
                    {
                        var type = xml.GetAttribute("Type") ?? string.Empty;
                        var target = xml.GetAttribute("Target");
                        if (!type.EndsWith("/hyperlink", StringComparison.OrdinalIgnoreCase) ||
                            !Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http" or "mailto"))
                            throw new InvalidDataException("The Word package contains an unsafe external relationship.");
                    }
                }
            }
            catch (XmlException ex) { throw new InvalidDataException("The Word package XML is malformed or contains prohibited declarations.", ex); }
        }
    }
}
