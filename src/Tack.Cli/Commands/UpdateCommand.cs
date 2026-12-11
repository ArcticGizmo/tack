using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using Spectre.Console;
using Spectre.Console.Cli;
using Velopack;
using Velopack.Sources;

namespace Tack.Cli.Commands;

// ---- update --------------------------------------------------------------------------------------

public sealed class UpdateSettings : CommandSettings
{
    [CommandOption("-c|--check")]
    [Description("Only report whether an update is available; don't install it.")]
    public bool Check { get; init; }
}

/// <summary>
/// Self-update from the GitHub releases feed via Velopack. Checks, downloads (with progress), then hands off
/// to the Velopack updater, which waits for this process to exit and swaps the install in place - silently,
/// with no restart (it's a CLI; the next <c>tack</c> you type is the new one). The post-update hook in
/// <see cref="InstallHook"/> then re-wires PATH and restamps shims with the new shim binary, exactly as an
/// install does. Only works in a Velopack install; a dev build (<c>run.bat</c>) is told so and bails.
///
/// An x64 tack on ARM64 Windows (installed before there was an ARM64 build, or with install.ps1 -Arch x64)
/// follows Velopack's x64 <c>win</c> channel forever, so it would keep updating to x64 and run every shim under
/// emulation. So first it looks for the native build on <see cref="WindowsArm64Channel"/> and, when there is
/// one at least as new, moves onto it: from then on the install follows that channel. This is an update, which
/// replaces only <c>current\</c>; reinstalling with the ARM64 Setup instead would replace all of
/// <c>%LocalAppData%\Tack</c>, config and managed installs included. Ported from perch's in-app switch.
/// </summary>
public sealed class UpdateCommand : AsyncCommand<UpdateSettings>
{
    /// <summary>The Velopack channel the native Windows ARM64 build is packed on (release.yml).</summary>
    public const string WindowsArm64Channel = "win-arm64";

    public override async Task<int> ExecuteAsync(CommandContext context, UpdateSettings settings)
    {
        string repoUrl = RepoUrl(Environment.GetEnvironmentVariable("TACK_REPO"), MetadataRepoUrl());
        var source = new GithubSource(repoUrl, accessToken: null, prerelease: false);
        var mgr = new UpdateManager(source);

        if (!mgr.IsInstalled)
        {
            AnsiConsole.MarkupLine("[yellow]this tack isn't a Velopack install[/] (a dev build?), so it can't update itself.");
            AnsiConsole.MarkupLine("[grey]install a release with install.ps1, or rebuild from source.[/]");
            return 1;
        }

        string current = mgr.CurrentVersion?.ToString() ?? "unknown";
        try
        {
            UpdateManager updater = mgr;
            UpdateInfo? info = null;
            bool switching = false;

            if (NativeSwitchChannel() is { } channel)
            {
                // ExplicitChannel + AllowVersionDowngrade is what lets Velopack offer the same-version lateral
                // move (x64 vX -> arm64 vX); without them it only ever looks at this install's own channel.
                var native = new UpdateManager(source, new UpdateOptions { ExplicitChannel = channel, AllowVersionDowngrade = true });
                UpdateInfo? found = null;
                await AnsiConsole.Status().StartAsync("Looking for the native ARM64 build...",
                    async _ => found = await native.CheckForUpdatesAsync());

                AnsiConsole.MarkupLine("[yellow]this is the x64 build of tack, running under emulation on ARM64 Windows.[/]");
                if (found is null)
                    AnsiConsole.MarkupLine("[grey]the latest release has no ARM64 build yet, so tack stays x64 for now; a later [green]tack update[/] moves it.[/]");
                else if (mgr.CurrentVersion is { } cv && found.TargetFullRelease.Version < cv)
                    AnsiConsole.MarkupLine($"[grey]the newest ARM64 build, v{Markup.Escape(found.TargetFullRelease.Version.ToString())}, is older than this " +
                        $"v{Markup.Escape(current)}, so tack stays x64 until a release has a newer one.[/]");
                else
                    (updater, info, switching) = (native, found, true);
            }

            if (!switching)
            {
                await AnsiConsole.Status().StartAsync("Checking for updates...",
                    async _ => info = await mgr.CheckForUpdatesAsync());

                if (info is null)
                {
                    AnsiConsole.MarkupLine($"[green]tack v{Markup.Escape(current)} is up to date.[/]");
                    return 0;
                }
            }

            string next = info!.TargetFullRelease.Version.ToString();
            string what = switching
                ? $"v{Markup.Escape(current)} (x64) -> [green]v{Markup.Escape(next)} (arm64)[/]"
                : $"v{Markup.Escape(current)} -> [green]v{Markup.Escape(next)}[/]";
            if (settings.Check)
            {
                AnsiConsole.MarkupLine($"[yellow]{(switching ? "native ARM64 build available" : "update available")}:[/] {what}");
                AnsiConsole.MarkupLine("[grey]run [green]tack update[/] to install it, and [green]tack changelog[/] afterwards to see what changed.[/]");
                return 0;
            }

            await AnsiConsole.Progress()
                .Columns(new TaskDescriptionColumn(), new ProgressBarColumn(), new PercentageColumn())
                .StartAsync(async ctx =>
                {
                    var task = ctx.AddTask($"Downloading v{Markup.Escape(next)}{(switching ? " (arm64)" : "")}");
                    await updater.DownloadUpdatesAsync(info, p => task.Value = p);
                    task.Value = 100;
                });

            // Launches the updater and tells it to wait for us to exit; returning below is that exit. The
            // post-update hook then restamps the shims from the new build, so they go native too.
            updater.WaitExitThenApplyUpdates(info.TargetFullRelease, silent: true, restart: false);

            AnsiConsole.MarkupLine($"[green]{(switching ? "switching tack to the native ARM64 build" : "updating tack")}[/] {what}. It finishes as this command exits.");
            AnsiConsole.MarkupLine("[grey]run [green]tack changelog[/] to see what changed.[/]");
            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]update failed:[/] {Markup.Escape(ex.Message)}");
            AnsiConsole.MarkupLine($"[grey]feed: {Markup.Escape(repoUrl)} (anonymous GitHub API calls are limited to 60/hour per IP)[/]");
            return 1;
        }
    }

    /// <summary>The GitHub repo URL to update from. <c>TACK_REPO</c> (<c>owner/name</c>, as install.ps1 takes it)
    /// wins, so a fork installed that way keeps updating from the fork; otherwise the build's RepositoryUrl.</summary>
    public static string RepoUrl(string? envRepo, string? metadataUrl)
    {
        if (!string.IsNullOrWhiteSpace(envRepo))
            return $"https://github.com/{envRepo.Trim().Trim('/')}";
        return string.IsNullOrWhiteSpace(metadataUrl) ? "https://github.com/ArcticGizmo/tack" : metadataUrl;
    }

    /// <summary>The channel of this machine's native build when this tack runs emulated, else null.</summary>
    public static string? NativeSwitchChannel() =>
        NativeSwitchChannel(OperatingSystem.IsWindows(), RuntimeInformation.ProcessArchitecture, RuntimeInformation.OSArchitecture);

    /// <summary>Only an x64 tack on ARM64 Windows has a native build to move to. .NET 10's OSArchitecture is the
    /// machine's real one even from an emulated process (measured in perch, and on this project's ARM64 box).</summary>
    public static string? NativeSwitchChannel(bool isWindows, Architecture process, Architecture os) =>
        isWindows && process == Architecture.X64 && os == Architecture.Arm64 ? WindowsArm64Channel : null;

    // Stamped from Directory.Build.props' RepositoryUrl by Tack.Cli.csproj, so the owner lives in one place.
    private static string? MetadataRepoUrl() =>
        Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "RepositoryUrl")?.Value;
}
