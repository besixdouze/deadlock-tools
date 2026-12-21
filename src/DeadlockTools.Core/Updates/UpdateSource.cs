namespace DeadlockTools.Core.Updates;

public enum UpdateSourceKind
{
    /// <summary>The releases of a GitHub repository (the default: the app's own repository).</summary>
    GitHubReleases,

    /// <summary>A release feed served over https (a folder that <c>vpk pack</c> wrote, put online).</summary>
    WebFeed,

    /// <summary>A local or network folder that <c>vpk pack</c> wrote; for testing a release before it is published.</summary>
    Folder,
}

/// <summary>Where the app looks for new versions. Configurable through <see cref="Variable"/>; the default is the
/// releases of <see cref="Branding.RepositoryUrl"/>.</summary>
public sealed record UpdateSource(UpdateSourceKind Kind, string Location)
{
    /// <summary>A GitHub repository URL, an https release feed, or a folder path.</summary>
    public const string Variable = "DEADLOCK_TOOLS_UPDATE_SOURCE";

    public string Description => Kind switch
    {
        UpdateSourceKind.GitHubReleases => $"the releases on {Location}",
        UpdateSourceKind.WebFeed => Location,
        _ => $"the folder {Location}",
    };

    /// <summary>
    /// The source to use: <paramref name="configured"/> when it is a valid source, else the repository's releases,
    /// with the reason in <paramref name="problem"/>. Plain http is refused except on this computer.
    /// </summary>
    public static UpdateSource Resolve(string? configured, string repositoryUrl, out string? problem)
    {
        problem = null;
        var fallback = new UpdateSource(UpdateSourceKind.GitHubReleases, repositoryUrl.TrimEnd('/'));
        if (string.IsNullOrWhiteSpace(configured))
        {
            return fallback;
        }

        var value = configured.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            if (uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback)
            {
                problem = $"{Variable} is plain http ({value}); updates are downloaded over https only, so the default source is used.";
                return fallback;
            }

            var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            return uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && segments.Length == 2
                ? new UpdateSource(UpdateSourceKind.GitHubReleases, $"https://github.com/{segments[0]}/{segments[1]}")
                : new UpdateSource(UpdateSourceKind.WebFeed, uri.AbsoluteUri);
        }

        if (Path.IsPathFullyQualified(value))
        {
            return new UpdateSource(UpdateSourceKind.Folder, value);
        }

        problem = $"{Variable} is neither a web address nor a full folder path ({value}); the default source is used.";
        return fallback;
    }
}
