using SkiliteScholar.Infrastructure.Storage;

namespace SkiliteScholar.Desktop.Hosting;

/// <summary>Allows an explicit isolated data folder without changing the normal user profile.</summary>
public static class StartupPaths
{
    public static ApplicationPaths Resolve(string[] args)
    {
        string? root = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i], "--data-root", StringComparison.OrdinalIgnoreCase))
                continue;

            if (root is not null || i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("Specify --data-root once, followed by an absolute folder path.");

            root = args[++i];
            if (string.IsNullOrWhiteSpace(root))
                throw new ArgumentException("The --data-root folder must not be empty.");
        }

        return root is null ? ApplicationPaths.CreateDefault() : new ApplicationPaths(root);
    }
}
