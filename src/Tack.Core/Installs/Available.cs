using System.Runtime.InteropServices;
using Tack.Core.Resolution;

namespace Tack.Core.Installs;

/// <summary>One row of <c>tack tool available</c>.</summary>
/// <param name="Unavailable">Why <c>tool install</c> would refuse it (no build for this architecture, no checksum),
/// or null when it can be installed. Only listed with <c>--all</c>.</param>
/// <param name="Emulated">The architecture it would be installed for when that isn't the host's own (no native
/// build, so the host would run it under emulation), otherwise null.</param>
public sealed record AvailableVersion(string Version, string? Lts, bool PreRelease, string? Unavailable, Architecture? Emulated = null);

/// <summary>
/// What <c>tack tool available</c> lists, newest first. By default the newest installable release of each line
/// (<see cref="IToolSource.LineSegments"/>), so Node shows one per major and Python one per minor. A prefix lists every
/// installable match, pre-releases included since you asked for that line. <c>--all</c> lists everything, with
/// what can't be installed marked and why.
/// </summary>
public static class Available
{
    public static IReadOnlyList<AvailableVersion> List(IToolSource source, IReadOnlyList<RemoteVersion> versions,
        Host host, string? prefix = null, bool all = false)
    {
        var sorted = versions.OrderByDescending(v => v.Version, VersionOrder.Comparer).Select(v => Row(v, host));

        if (all)
            return sorted.ToList();

        if (prefix is { Length: > 0 } p)
        {
            p = p.Trim().ToLowerInvariant();
            if (p.Length > 1 && p[0] == 'v' && char.IsAsciiDigit(p[1])) p = p[1..];
            return sorted.Where(r => r.Unavailable is null && (r.Version == p || r.Version.StartsWith(p + ".", StringComparison.Ordinal)))
                .ToList();
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        return sorted.Where(r => r.Unavailable is null && !r.PreRelease && seen.Add(Line(r.Version, source.LineSegments))).ToList();
    }

    private static AvailableVersion Row(RemoteVersion v, Host host)
    {
        if (VersionSpec.Build(v, host) is { } build)
            return new AvailableVersion(v.Version, v.Lts, v.PreRelease, null, build.Emulated ? build.Arch : null);
        string why = host.All.Any(v.Archives.ContainsKey) ? "no checksum published" : $"no {host.Describe()} build";
        return new AvailableVersion(v.Version, v.Lts, v.PreRelease, why);
    }

    private static string Line(string version, int segments) => string.Join('.', version.Split('.').Take(segments));
}
