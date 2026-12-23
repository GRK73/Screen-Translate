using System.Net;
using System.Net.Http.Headers;

namespace ScreenTranslate.Core.Models;

public readonly record struct DownloadProgress(string FileName, long Received, long Total)
{
    public double Fraction => Total == 0 ? 1 : (double)Received / Total;
}

/// <summary>Keeps model files on disk and downloads missing ones, resuming partial downloads.</summary>
public sealed class ModelStore(string root, HttpClient http)
{
    private const int Attempts = 5;

    public string Root { get; } = root;

    /// <summary>A connection that sends nothing for this long is given up and the download resumed on a new one.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public string PathOf(ModelFile file) => Path.Combine(Root, file.RelativePath);

    public bool Has(ModelFile file) => new FileInfo(PathOf(file)) is { Exists: true } info && info.Length == file.Size;

    public async Task EnsureAsync(IEnumerable<ModelFile> files, IProgress<DownloadProgress>? progress, CancellationToken cancellation)
    {
        var missing = files.Where(f => !Has(f)).ToList();
        long total = missing.Sum(f => f.Size), done = 0;
        foreach (var file in missing)
        {
            long before = done;
            await DownloadAsync(file, n => progress?.Report(new(Path.GetFileName(file.RelativePath), before + n, total)), cancellation);
            done += file.Size;
        }
    }

    private async Task DownloadAsync(ModelFile file, Action<long> report, CancellationToken cancellation)
    {
        string target = PathOf(file), partial = target + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await FetchAsync(file, partial, report, cancellation);
                File.Move(partial, target, overwrite: true);
                return;
            }
            catch (Exception e) when (attempt < Attempts && !cancellation.IsCancellationRequested
                                      && e is HttpRequestException or IOException or OperationCanceledException)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2), cancellation);
            }
        }
    }

    private async Task FetchAsync(ModelFile file, string partial, Action<long> report, CancellationToken cancellation)
    {
        long have = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (have > file.Size)
        {
            File.Delete(partial);
            have = 0;
        }
        if (have < file.Size)
        {
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            stall.CancelAfter(StallTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, file.Url);
            if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            response.EnsureSuccessStatusCode();
            bool resumed = response.StatusCode == HttpStatusCode.PartialContent;
            if (!resumed) have = 0;

            await using var input = await response.Content.ReadAsStreamAsync(stall.Token);
            await using var output = new FileStream(partial, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write);
            var buffer = new byte[1 << 17];
            long lastReport = Environment.TickCount64;
            int read;
            while ((read = await input.ReadAsync(buffer, stall.Token)) > 0)
            {
                stall.CancelAfter(StallTimeout);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellation);
                have += read;
                if (Environment.TickCount64 - lastReport < 100) continue;
                lastReport = Environment.TickCount64;
                report(have);
            }
        }
        if (have != file.Size)
            throw new IOException($"{file.RelativePath}: received {have} of {file.Size} bytes.");
        report(have);
    }
}
