namespace SamLoader.Gui;

/// <summary>Public addresses of the project. The repo name also appears in build/release.ps1 and oss/README.md.</summary>
internal static class AppLinks
{
    /// <summary>The public source repo (GPL-3.0); its GitHub releases are the update feed.</summary>
    public static readonly Uri SourceRepository = new("https://github.com/cjrlabs/SamFlashTool-OSS");

    /// <summary>The newest release that is not a pre-release (a plain download, no GitHub API).</summary>
    public static readonly Uri LatestReleaseDownload = new(SourceRepository + "/releases/latest/download/");
}
