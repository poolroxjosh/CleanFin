using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CleanFin;

public sealed class FilteredPlayback(IMediaEncoder encoder, IHostApplicationLifetime application, ILogger<FilteredPlayback> logger)
{
    private readonly SemaphoreSlim _slot = new(1);
    private readonly ConcurrentDictionary<Guid, Job> _jobs = new();
    private bool _initialized;
    private static string DirectoryPath => Path.Combine(Plugin.Instance!.RecordDirectory, "renders");

    internal sealed class Job(string key, long duration)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string PlaybackToken { get; } = RandomNumberGenerator.GetHexString(48);
        public string Key { get; } = key;
        public long Duration { get; } = duration;
        public DateTimeOffset Expires { get; set; }
        public string Output => Path.Combine(DirectoryPath, Id.ToString("N") + ".mp4");
        public volatile string State = "preparing";
        public long RenderedMs;
        public CancellationTokenSource Cancellation { get; } = new();
    }

    internal Job Start(MediaSelection source, Guid itemId, SavedRecord saved, string[] categories)
    {
        var selected = saved.Record.Events.Where(e => categories.Contains(e.Category, StringComparer.Ordinal)).ToArray();
        if (selected.Length == 0 && saved.Record.Events.Length != 0)
            throw new FormatException("Choose at least one category to filter.");
        var plan = RenderPlan.Create(selected, 0, source.Identity.RuntimeMs);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(itemId + "|" + saved.Version + "|" + source.Binding
            + "|" + string.Join(",", categories.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)))));
        if (!_slot.Wait(0))
            return _jobs.Values.FirstOrDefault(j => j.Key == key && j.State == "preparing")
                ?? throw new FormatException("Another CleanFin render is in progress.");

        try
        {
            Initialize();
            Prune();
            var ready = _jobs.Values.FirstOrDefault(j => j.Key == key && j.State == "ready" && File.Exists(j.Output));
            if (ready is not null)
            {
                _slot.Release();
                return ready;
            }

            var job = new Job(key, plan.DurationMs);
            _jobs[job.Id] = job;
            _ = Task.Run(() => RenderJob(job, plan, source));
            return job;
        }
        catch
        {
            _slot.Release();
            throw;
        }
    }

    internal Job? Find(Guid id) => _jobs.TryGetValue(id, out var job)
        && (job.State == "preparing" || job.Expires > DateTimeOffset.UtcNow) ? job : null;

    internal async Task<FileStream> Preview(MediaSelection source, RenderPlan plan, long start, CancellationToken ct)
    {
        if (!await _slot.WaitAsync(0, ct)) throw new FormatException("Another CleanFin render is in progress.");
        var temp = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".preview.mp4");
        try
        {
            Initialize();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, application.ApplicationStopping);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            await Run(plan, source, temp, start, preview: true, null, deadline.Token);
            return new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        }
        catch
        {
            RemoveFile(temp);
            throw;
        }
        finally { _slot.Release(); }
    }

    private async Task RenderJob(Job job, RenderPlan plan, MediaSelection source)
    {
        var temp = job.Output + ".tmp.mp4";
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(application.ApplicationStopping, job.Cancellation.Token);
            deadline.CancelAfter(TimeSpan.FromHours(8));
            await Run(plan, source, temp, 0, preview: false, progress => Interlocked.Exchange(ref job.RenderedMs, progress), deadline.Token);
            File.Move(temp, job.Output);
            job.Expires = DateTimeOffset.UtcNow.AddHours(4);
            job.State = "ready";
            Prune();
        }
        catch (Exception exception)
        {
            logger.LogWarning("CleanFin filtered render ended with {Result}", exception.GetType().Name);
            job.Expires = DateTimeOffset.UtcNow.AddMinutes(30);
            job.State = exception is OperationCanceledException ? "cancelled" : "failed";
        }
        finally
        {
            RemoveFile(temp);
            _slot.Release();
        }
    }

    private async Task Run(RenderPlan plan, MediaSelection source, string output, long start, bool preview,
        Action<long>? report, CancellationToken ct)
    {
        if (!source.FileMatches()) throw new IOException("The media changed before rendering.");
        using var process = Process.Start(plan.Command(encoder.EncoderPath, source, output, start, preview))
            ?? throw new IOException("FFmpeg did not start.");
        var error = process.StandardError.ReadToEndAsync();
        var progress = ReadProgress(process.StandardOutput, report);
        using var cancel = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        await process.WaitForExitAsync();
        await progress;
        var details = await error;
        ct.ThrowIfCancellationRequested();
        if (!source.FileMatches()) throw new IOException("The media changed while rendering.");
        if (process.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length == 0)
        {
            logger.LogDebug("CleanFin FFmpeg returned {ExitCode}: {Details}", process.ExitCode, details.Trim());
            throw new IOException("FFmpeg could not render this media.");
        }
    }

    private static async Task ReadProgress(StreamReader output, Action<long>? report)
    {
        while (await output.ReadLineAsync() is { } line)
            if (report is not null && line.StartsWith("out_time_us=", StringComparison.Ordinal)
                && long.TryParse(line.AsSpan(12), CultureInfo.InvariantCulture, out var time))
                report(time / 1000);
    }

    private void Initialize()
    {
        if (_initialized) return;
        Directory.CreateDirectory(DirectoryPath);
        foreach (var file in Directory.EnumerateFiles(DirectoryPath, "*.mp4")) RemoveFile(file);
        _initialized = true;
    }

    private void Prune()
    {
        var jobs = _jobs.Values.Where(j => j.State != "preparing").ToArray();
        var extra = jobs.Where(j => j.State == "ready").OrderByDescending(j => j.Expires).Skip(2);
        foreach (var job in jobs.Where(j => j.Expires <= DateTimeOffset.UtcNow).Concat(extra).Distinct())
            if (_jobs.TryRemove(job.Id, out _)) RemoveFile(job.Output);
    }

    private void RemoveFile(string path)
    {
        try { File.Delete(path); }
        catch (IOException e) { logger.LogDebug("CleanFin could not remove a render: {Result}", e.GetType().Name); }
        catch (UnauthorizedAccessException e) { logger.LogDebug("CleanFin could not remove a render: {Result}", e.GetType().Name); }
    }
}
