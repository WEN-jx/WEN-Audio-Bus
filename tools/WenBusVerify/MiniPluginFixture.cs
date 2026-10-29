namespace WenBusVerify;

/// <summary>
/// Where the VST3 test plugin lives, and how to say so when it is not there.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this is resolved rather than written down once.</b> The fixture is a plugin the project
/// wrote itself so that a host can be tested against something whose behaviour is known. It is not
/// part of the product, and it was built in a scratch tree whose location has already moved once.
/// Twelve cases depend on it, and all twelve reported "absent" together — not because the plugin
/// had gone, but because the path had. A case that is blocked for the wrong reason is worse than no
/// case: it looks like evidence that a thing was not tested, when in fact it was never reached.
/// </para>
/// <para>
/// <b>The order matters.</b> The environment variable wins, because a machine that builds the
/// fixture somewhere else should be able to say so without editing this file. The original path is
/// checked before the known alternative so that a machine where it really is at the documented
/// place keeps using that one. A repository-relative copy is last, for a checkout that carries the
/// fixture with it.
/// </para>
/// </remarks>
internal static class MiniPluginFixture
{
    /// <summary>The file name the fixture is always built under.</summary>
    private const string FileName = "WenMiniPlugin.vst3";

    /// <summary>Set this to point the suite at a fixture built anywhere else.</summary>
    private const string OverrideVariable = "WEN_MINI_PLUGIN";

    /// <summary>
    /// Where to look, in order. Relative entries are taken against the repository root.
    /// </summary>
    private static readonly string[] Candidates =
    [
        @"E:\V2Lab\out\vst3mini\" + FileName,
        @"E:\项目\V2Lab\out\vst3mini\" + FileName,
        @"V2Lab\out\vst3mini\" + FileName,
        @"tools\vst3mini\" + FileName,
    ];

    private static string? _resolved;
    private static bool _looked;

    /// <summary>The fixture, or null when no candidate and no override names a file that exists.</summary>
    public static string? Path
    {
        get
        {
            if (!_looked)
            {
                _resolved = Resolve();
                _looked = true;
            }

            return _resolved;
        }
    }

    /// <summary>True when the fixture was found.</summary>
    public static bool Exists => Path is not null;

    /// <summary>The fixture's directory, for scans that take a directory rather than a file.</summary>
    public static string? Directory => Path is { } path ? System.IO.Path.GetDirectoryName(path) : null;

    /// <summary>
    /// What to tell the user when it is missing: every place that was looked in, and how to build it.
    /// </summary>
    public static string MissingReason
    {
        get
        {
            var looked = new List<string>(Candidates.Length + 1);

            var overridePath = Environment.GetEnvironmentVariable(OverrideVariable);
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                looked.Add(overridePath);
            }

            looked.AddRange(Candidates);

            return "the plugin fixture is absent; looked for "
                   + string.Join(", ", looked)
                   + ". Build it from its source with its own build.py, or set "
                   + OverrideVariable + " to where it already is.";
        }
    }

    /// <summary>Same, for a case that needs the directory rather than the file.</summary>
    public static string MissingDirectoryReason
    {
        get
        {
            var overridePath = Environment.GetEnvironmentVariable(OverrideVariable);
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                return "the fixture directory is absent: "
                       + System.IO.Path.GetDirectoryName(overridePath)
                       + ". Set " + OverrideVariable + " to a built fixture.";
            }

            return "the fixture directory is absent; looked under "
                   + string.Join(", ", Array.ConvertAll(Candidates, static c =>
                       System.IO.Path.GetDirectoryName(c) ?? c))
                   + ". Set " + OverrideVariable + " to a built fixture.";
        }
    }

    /// <summary>How the fixture is described in a case's "why this is blocked" line.</summary>
    public static string Requirement =>
        "The fixture " + (Path ?? FileName) + " exists, or " + OverrideVariable + " points at it.";

    private static string? Resolve()
    {
        var overridePath = Environment.GetEnvironmentVariable(OverrideVariable);
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
        {
            return System.IO.Path.GetFullPath(overridePath);
        }

        var repoRoot = FindRepositoryRoot();
        if (repoRoot is null)
        {
            return null;
        }

        foreach (var candidate in Candidates)
        {
            var full = System.IO.Path.IsPathRooted(candidate)
                ? candidate
                : System.IO.Path.GetFullPath(System.IO.Path.Combine(repoRoot, candidate));

            if (File.Exists(full))
            {
                return full;
            }
        }

        return null;
    }

    /// <summary>
    /// Walks up from the verifier's own directory to the root of the checkout.
    /// </summary>
    /// <remarks>
    /// The suite is given the repository root on its command line, but the fixture is looked for
    /// from a static context that does not have it. Walking up to the marker files is the same
    /// answer by a different route, and it cannot disagree with the command line in practice
    /// because both describe one checkout.
    /// </remarks>
    private static string? FindRepositoryRoot()
    {
        var directory = new System.IO.DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (directory.GetFiles("*.sln").Length > 0 || directory.GetFiles("*.slnx").Length > 0)
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
