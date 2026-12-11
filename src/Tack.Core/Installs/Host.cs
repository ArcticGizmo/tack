using System.Runtime.InteropServices;

namespace Tack.Core.Installs;

/// <summary>
/// The architectures this machine can run tools built for (I6): its native one, then any it runs under emulation,
/// in order of preference. tack installs a native build whenever one exists and falls back to an emulated one, with
/// a warning, only when none does.
/// </summary>
/// <param name="Native">What the OS is built for. Detected from the OS rather than from tack's own process, which may
/// itself be running under emulation.</param>
/// <param name="Emulates">Architectures the OS runs under emulation, best first. Windows 11 on Arm runs x64; Windows
/// 10 on Arm ran only x86, which tack doesn't install.</param>
public sealed record Host(Architecture Native, IReadOnlyList<Architecture> Emulates)
{
    /// <summary>Windows 11's first build, the first Windows on Arm that emulates x64.</summary>
    public const int FirstX64EmulatingBuild = 22000;

    /// <summary>A host that runs only its own architecture.</summary>
    public static Host NativeOnly(Architecture native) => new(native, Array.Empty<Architecture>());

    /// <summary>This machine.</summary>
    public static Host Current() => Detect(RuntimeInformation.OSArchitecture, Environment.OSVersion.Version);

    public static Host Detect(Architecture native, Version os) =>
        native == Architecture.Arm64 && os.Build >= FirstX64EmulatingBuild
            ? new Host(native, new[] { Architecture.X64 })
            : NativeOnly(native);

    /// <summary><see cref="Native"/>, then each of <see cref="Emulates"/>.</summary>
    public IEnumerable<Architecture> All => Emulates.Prepend(Native);

    /// <summary>"arm64", or "arm64 or x64" when x64 runs here too: the builds that would do.</summary>
    public string Describe() => string.Join(" or ", All.Select(VersionSpec.ArchName));
}

/// <summary>A version <see cref="VersionSpec.Resolve"/> picked, and the build of it to install.</summary>
public sealed record Resolved(RemoteVersion Remote, Architecture Arch, bool Emulated)
{
    public string Version => Remote.Version;
}
