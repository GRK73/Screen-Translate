using System.Net;
using ScreenTranslate.Core.Models;

namespace ScreenTranslate.Tests;

public sealed class ModelStoreTests : IDisposable
{
    private static readonly byte[] Content = [.. Enumerable.Range(0, 5000).Select(i => (byte)i)];
    private static readonly ModelFile File1 = new("a/model.bin", "https://models.test/model.bin", Content.Length);
    private readonly string _folder = Directory.CreateTempSubdirectory("models").FullName;

    [Fact]
    public async Task ResumesPartialDownload()
    {
        var server = new FakeServer();
        var store = new ModelStore(_folder, new HttpClient(server));
        Directory.CreateDirectory(Path.Combine(_folder, "a"));
        File.WriteAllBytes(store.PathOf(File1) + ".part", Content[..2000]);

        await store.EnsureAsync([File1], null, default);

        Assert.Equal(Content, File.ReadAllBytes(store.PathOf(File1)));
        Assert.Equal([2000L], server.Offsets);
    }

    [Fact]
    public async Task ResumesWhenTheConnectionGoesSilent()
    {
        var server = new FakeServer { SilentAfter = 3000 };
        var store = new ModelStore(_folder, new HttpClient(server)) { StallTimeout = TimeSpan.FromMilliseconds(200) };

        await store.EnsureAsync([File1], null, default).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(Content, File.ReadAllBytes(store.PathOf(File1)));
        Assert.Equal([0L, 3000L], server.Offsets);
    }

    [Fact]
    public async Task SkipsFilesThatAreComplete()
    {
        var server = new FakeServer();
        var store = new ModelStore(_folder, new HttpClient(server));
        await store.EnsureAsync([File1], null, default);
        await store.EnsureAsync([File1], null, default);
        Assert.True(store.Has(File1));
        Assert.Single(server.Offsets);
    }

    public void Dispose() => Directory.Delete(_folder, true);

    private sealed class FakeServer : HttpMessageHandler
    {
        public List<long> Offsets { get; } = [];

        /// <summary>The first response stops after this many bytes without closing the connection.</summary>
        public int? SilentAfter { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int from = (int)(request.Headers.Range?.Ranges.First().From ?? 0);
            Offsets.Add(from);
            return Task.FromResult(new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = SilentAfter is { } length && Offsets.Count == 1
                    ? new StreamContent(new SilentStream(Content[..length]))
                    : new ByteArrayContent(Content[from..]),
            });
        }
    }

    private sealed class SilentStream(byte[] content) : MemoryStream(content)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await base.ReadAsync(buffer, cancellationToken);
            if (read == 0) await Task.Delay(Timeout.Infinite, cancellationToken);
            return read;
        }
    }
}
