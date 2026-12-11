using System.ComponentModel;
using System.Reflection;
using Spectre.Console;
using Spectre.Console.Cli;
using Tack.Core;
using Tack.Core.Changelog;
using Tack.Core.Config;
using Tack.Core.Installs;
using Tack.Core.Resolution;

namespace Tack.Cli.Commands;

// ---- tool available ------------------------------------------------------------------------------

public sealed class ToolsAvailableSettings : CommandSettings
{
    [CommandArgument(0, "<tool>")]
    [Description("node or python.")]
    public string Tool { get; init; } = "";

    [CommandArgument(1, "[prefix]")]
    [Description("List every version in one line, e.g. 20 or 3.12 (pre-releases included).")]
    public string? Prefix { get; init; }

    [CommandOption("-a|--all")]
    [Description("List every version, including ones tack can't install here and why.")]
    public bool All { get; init; }

    [CommandOption("--refresh")]
    [Description("Fetch the list of versions again, even if tack read it in the last hour.")]
    public bool Refresh { get; init; }
}

/// <summary><c>tack tool available</c>: what <c>tool install</c> could install here, newest first, with what you
/// already have marked. Works offline from the cached list, and says how old it is.</summary>
public sealed class ToolsAvailableCommand : AsyncCommand<ToolsAvailableSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, ToolsAvailableSettings settings)
    {
        if (ToolSources.Find(settings.Tool) is not { } source)
        {
            AnsiConsole.MarkupLine($"[red]tack can't install '{Markup.Escape(settings.Tool)}'.[/] It installs " +
                $"{Markup.Escape(string.Join(" and ", ToolSources.All.Select(s => s.Tool)))}.");
            return 1;
        }

        var host = Host.Current();
        string arch = VersionSpec.ArchName(host.Native);
        IndexResult index;
        try
        {
            using var net = new HttpDownloader(ToolsInstallCommand.UserAgent());
            index = await ToolsInstallCommand.Spin($"Reading {source.Publisher}'s versions...", () =>
                new IndexCache(TackPaths.User.InstallsCacheDir).LoadAsync(source, net.GetStringAsync, settings.Refresh));
        }
        catch (InstallException e)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(e.Message)}[/]");
            return 1;
        }

        var rows = Available.List(source, index.Versions, host, settings.Prefix, settings.All);
        if (rows.Count == 0)
        {
            AnsiConsole.MarkupLine(settings.Prefix is { Length: > 0 } p
                ? $"[yellow]{Markup.Escape(source.Publisher)} has nothing tack can install for {Markup.Escape(source.Tool)} {Markup.Escape(p)} on Windows {arch}.[/] [grey](--all lists everything)[/]"
                : $"[yellow]{Markup.Escape(source.Publisher)} lists nothing tack can install on Windows {arch}.[/]");
            return 0;
        }

        var registered = new TackEnvironment().Load().Tools.TryGetValue(source.Tool, out var tool)
            ? tool.Versions
            : new Dictionary<string, InstalledVersion>(StringComparer.OrdinalIgnoreCase);

        string Note(AvailableVersion r) => registered.TryGetValue(r.Version, out var iv)
            ? iv.Install is null ? "[grey]registered (tool add)[/]" : "[green]installed[/]"
            : r.Unavailable is { } why ? $"[grey]can't install: {Markup.Escape(why)}[/]"
            : string.Join(", ", new[]
              {
                  r.PreRelease ? "[yellow]pre-release[/]" : null,
                  r.Emulated is { } e ? $"[yellow]{VersionSpec.ArchName(e)} only, runs emulated[/]" : null,
              }.OfType<string>());
        bool anyNote = rows.Any(r => Note(r).Length > 0);

        var table = new Table().RoundedBorder();
        table.AddColumn(new TableColumn("version").NoWrap());
        if (source.HasLts) table.AddColumn("lts");
        if (anyNote) table.AddColumn("");
        foreach (var r in rows)
        {
            var cells = new List<string> { Markup.Escape(r.Version) };
            if (source.HasLts) cells.Add(r.Lts is { } lts ? Markup.Escape(lts) : "");
            if (anyNote) cells.Add(Note(r));
            table.AddRow(cells.ToArray());
        }

        string what = settings.All ? "every version" : settings.Prefix is { Length: > 0 } pre ? $"{pre}.x" : "the newest of each line";
        AnsiConsole.MarkupLine($"[grey]{Markup.Escape(source.Tool)} from {Markup.Escape(source.Publisher)} for Windows {arch}: {Markup.Escape(what)}[/]");
        AnsiConsole.Write(table);
        if (index.Offline is not null)
            AnsiConsole.MarkupLine($"[yellow]offline: this is the list from {ToolsInstallCommand.Ago(index.CachedAt!.Value)}[/] [grey]({Markup.Escape(index.Offline)})[/]");
        else if (index.CachedAt is { } at)
            AnsiConsole.MarkupLine($"[grey]list fetched {ToolsInstallCommand.Ago(at)}; --refresh fetches it again[/]");
        AnsiConsole.MarkupLine($"[grey]install one with [green]tack tool install {Markup.Escape(source.Tool)}@<version>[/]" +
            (settings.Prefix is null && !settings.All ? $"; [green]tack tool available {Markup.Escape(source.Tool)} <line>[/] lists a whole line[/]" : "[/]"));
        return 0;
    }
}

// ---- tool install --------------------------------------------------------------------------------

public sealed class ToolsInstallSettings : CommandSettings
{
    [CommandArgument(0, "<tool@version>")]
    [Description("e.g. node@20, node@lts, python@3.12 or python@latest. A prefix installs its newest release.")]
    public string Spec { get; init; } = "";

    [CommandOption("--refresh")]
    [Description("Fetch the list of versions again, even if tack read it in the last hour.")]
    public bool Refresh { get; init; }

    public override ValidationResult Validate()
    {
        var s = ToolSpec.Parse(Spec);
        if (string.IsNullOrEmpty(s.Tool) || string.IsNullOrEmpty(s.Version))
            return ValidationResult.Error("Specify tool@version, e.g. node@20, node@lts or python@3.12");
        return ValidationResult.Success();
    }
}

/// <summary>
/// <c>tack tool install</c> (ADR 0003): resolve the spec against the source's index, download, check and unpack it
/// into <c>installs\&lt;tool&gt;\&lt;version&gt;</c>, then register it exactly as <c>tool add</c> would. Core does all of
/// it; this command shows progress, turns Ctrl-C into a clean cancel, and reports.
/// </summary>
public sealed class ToolsInstallCommand : AsyncCommand<ToolsInstallSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, ToolsInstallSettings settings)
    {
        var spec = ToolSpec.Parse(settings.Spec);
        if (ToolSources.Find(spec.Tool) is not { } source)
        {
            AnsiConsole.MarkupLine($"[red]tack can't install '{Markup.Escape(spec.Tool)}'.[/] It installs " +
                $"{Markup.Escape(string.Join(" and ", ToolSources.All.Select(s => s.Tool)))}; for anything else, install it " +
                $"yourself and register it with [green]tack tool add {Markup.Escape(spec.Tool)}@<version> <binDir>[/].");
            return 1;
        }

        // Ctrl-C cancels cleanly (staging deleted, nothing registered) instead of killing us mid-unpack.
        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cancel.Cancel(); };
        Console.CancelKeyPress += onCancel;
        try
        {
            return await Install(source, spec.Version!, settings.Refresh, cancel.Token);
        }
        catch (InstallException e)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(e.Message)}[/]");
            return 1;
        }
        catch (OperationCanceledException)
        {
            AnsiConsole.MarkupLine("[yellow]cancelled[/] [grey]- nothing was installed.[/]");
            return 130;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static async Task<int> Install(IToolSource source, string requested, bool refresh, CancellationToken cancel)
    {
        var env = new TackEnvironment();
        var host = Host.Current();
        using var net = new HttpDownloader(UserAgent());

        // 1. Which version.
        var index = await Spin($"Reading {source.Publisher}'s versions...", () =>
            new IndexCache(TackPaths.User.InstallsCacheDir).LoadAsync(source, net.GetStringAsync, refresh, cancel));
        if (index.Offline is not null)
            AnsiConsole.MarkupLine($"[yellow]using the list of versions from {Ago(index.CachedAt!.Value)}[/] [grey]({Markup.Escape(index.Offline)})[/]");
        var resolved = VersionSpec.Resolve(source, index.Versions, requested, host);
        string version = resolved.Version;
        if (!string.Equals(requested.Trim(), version, StringComparison.OrdinalIgnoreCase))
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(source.Tool)}@{Markup.Escape(requested.Trim())} ->[/] {Markup.Escape(version)}");

        // 2. Already there? (I8) A managed version is a no-op; one tack didn't install is never replaced.
        if (env.Load().Tools.TryGetValue(source.Tool, out var tool) && tool.Versions.TryGetValue(version, out var existing))
        {
            if (existing.Install is null)
            {
                AnsiConsole.MarkupLine($"[red]{Markup.Escape(source.Tool)}@{Markup.Escape(version)} is already registered from " +
                    $"{Markup.Escape(existing.BinDir)}, which tack didn't install.[/] Remove it first with " +
                    $"[green]tack tool remove {Markup.Escape(source.Tool)}@{Markup.Escape(version)}[/], then install it again.");
                return 1;
            }
            if (Directory.Exists(existing.BinDir))
            {
                AnsiConsole.MarkupLine($"[green]{Markup.Escape(source.Tool)} {Markup.Escape(version)} is already installed[/] " +
                    $"[grey]({Markup.Escape(existing.BinDir)})[/]");
                return 0;
            }
            AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(source.Tool)} {Markup.Escape(version)}'s folder is missing,[/] so tack is installing it again.");
        }

        // 3. The plan (Node's hashes are a separate file). An emulated build is said before it's downloaded (I6).
        if (resolved.Emulated)
            AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(source.Publisher)} has no Windows {VersionSpec.ArchName(host.Native)} build of " +
                $"{Markup.Escape(source.Tool)} {Markup.Escape(version)}, so tack is installing the {VersionSpec.ArchName(resolved.Arch)} build,[/] " +
                $"which Windows runs under emulation (slower to start and run).");
        string? checksums = resolved.Remote.ChecksumsUrl is { } sums
            ? await Spin("Fetching checksums...", () => net.GetStringAsync(sums, cancel))
            : null;
        var plan = source.Plan(resolved.Remote, resolved.Arch, checksums);

        // 4. Download, check, unpack, place, post-install.
        var installer = new Installer(TackPaths.User.InstallsDir, net, new ProcessRunner());
        var installed = await RunWithProgress(installer, plan, $"{source.Tool} {version}", cancel);

        // 5. Register, as tool add does. Loaded again so nothing changed during the download is lost.
        var config = env.Load();
        bool isDefault = ToolRegistry.Register(config, source.Tool, version, installed);
        env.Save(config);

        AnsiConsole.MarkupLine($"[green]installed[/] {Markup.Escape(source.Tool)}@{Markup.Escape(version)} " +
            $"[grey]({VersionSpec.ArchName(resolved.Arch)}{(resolved.Emulated ? ", emulated" : "")})[/] -> {Markup.Escape(installed.BinDir)}");
        AnsiConsole.MarkupLine($"[grey]exposes:[/] {Markup.Escape(string.Join(", ", installed.Exposes))}");
        if (isDefault)
            AnsiConsole.MarkupLine($"[grey]it's the default {Markup.Escape(source.Tool)}, as the first version registered.[/]");
        Shims.Sync(env, config);
        ToolsAddCommand.Reach(env, config, installed.Exposes, OperatingSystem.IsWindows() ? CommandSearch.Current() : null);
        return 0;
    }

    /// <summary>How long a wait for the first byte goes before the spinner says why it might be taking a while.</summary>
    private static readonly TimeSpan SlowStart = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Run the install with a spinner until bytes flow, then a progress bar. Until the server starts sending, the size
    /// isn't known, and a network that scans downloads (a TLS-inspecting gateway such as Cato or Zscaler) holds an
    /// archive until it has fetched and checked all of it: 20 seconds for Node's 30 MB zip on the machine this was
    /// found on. So the wait is shown as a wait, with the time and the likely reason once it's slow.
    /// </summary>
    private static async Task<InstalledVersion> RunWithProgress(Installer installer, InstallPlan plan, string what,
        CancellationToken cancel)
    {
        var flowing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new object();
        ProgressTask? bar = null;
        InstallProgress? latest = null;
        var report = new Inline<InstallProgress>(p =>
        {
            lock (gate)
            {
                latest = p;
                if (bar is not null) Show(bar, p);
            }
            if (p.Stage != InstallStage.Downloading || p.Download is { Received: > 0 })
                flowing.TrySetResult();
        });
        var install = installer.InstallAsync(plan, report, cancel);

        string host = Markup.Escape(plan.Url.Host);
        string waiting = $"Waiting for {host} to send {Markup.Escape(what)}...";
        await AnsiConsole.Status().StartAsync(waiting, async ctx =>
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (await Task.WhenAny(flowing.Task, install, Task.Delay(1000, CancellationToken.None)) is var done
                   && done != flowing.Task && done != install)
            {
                if (waited.Elapsed >= SlowStart)
                    ctx.Status($"{waiting} {(int)waited.Elapsed.TotalSeconds}s [grey](some networks scan a download in full before passing it on)[/]");
            }
        });

        // Finished, failed or cancelled while still waiting: that's the result (an exception surfaces here).
        if (install.IsCompleted) return await install;

        InstalledVersion installed = null!;
        await AnsiConsole.Progress()
            .AutoClear(true)
            .Columns(new TaskDescriptionColumn(), new ProgressBarColumn(), new PercentageColumn(), new DownloadedColumn())
            .StartAsync(async ctx =>
            {
                lock (gate)
                {
                    bar = ctx.AddTask($"Downloading {Markup.Escape(what)}");
                    if (latest is { } l) Show(bar, l);
                }
                installed = await install;
                bar.Value = bar.MaxValue;
            });
        return installed;
    }

    // One progress bar through the stages: bytes while downloading, then indeterminate with the stage's name.
    private static void Show(ProgressTask task, InstallProgress p)
    {
        if (p.Stage == InstallStage.Downloading && p.Download is { } d)
        {
            if (d.Total is { } total && total > 0)
            {
                task.IsIndeterminate = false;
                task.MaxValue = total;
            }
            else
            {
                // No size from the server: count what's arrived rather than show a made-up total.
                task.IsIndeterminate = true;
                task.MaxValue = Math.Max(d.Received, 1);
            }
            task.Value = d.Received;
            return;
        }
        task.IsIndeterminate = true;
        task.Description = p.Stage switch
        {
            InstallStage.Verifying => "Checking the SHA-256",
            InstallStage.Unpacking => "Unpacking",
            InstallStage.Placing => "Moving into place",
            InstallStage.PostInstall => Markup.Escape(p.Detail ?? "Finishing"),
            _ => task.Description,
        };
    }

    internal static async Task<T> Spin<T>(string status, Func<Task<T>> work)
    {
        T result = default!;
        await AnsiConsole.Status().StartAsync(status, async _ => result = await work());
        return result;
    }

    internal static string Ago(DateTimeOffset at)
    {
        var age = DateTimeOffset.UtcNow - at;
        return age.TotalMinutes < 90 ? Count(Math.Max(1, (int)age.TotalMinutes), "minute")
            : age.TotalHours < 48 ? Count((int)age.TotalHours, "hour")
            : Count((int)age.TotalDays, "day");

        static string Count(int n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")} ago";
    }

    internal static string UserAgent() => $"tack/{VersionInfo.Of(Assembly.GetExecutingAssembly())} (+https://github.com/ArcticGizmo/tack)";

    // Reports on the caller's thread. Progress<T> posts to the thread pool, which can deliver stages out of order.
    private sealed class Inline<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
