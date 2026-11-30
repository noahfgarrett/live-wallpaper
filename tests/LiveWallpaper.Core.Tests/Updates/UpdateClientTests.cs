using System.Net;
using System.Security.Cryptography;
using LiveWallpaper.Core.Updates;

namespace LiveWallpaper.Core.Tests.Updates;

public sealed class UpdateClientTests : IDisposable
{
    private static readonly ReleaseVersion V031 = new(0, 3, 1);
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(100);
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private static string FixtureJson() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "releases.json"));

    private static UpdateClient Client(FakeHandler handler, ReleaseVersion? running = null) =>
        new(UpdateClient.CreateHttpClient(running ?? V031, handler), UpdateClient.DefaultReleasesUri, ShortTimeout, ShortTimeout);

    private static HttpResponseMessage Respond(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };

    private static UpdateOffer Offer(byte[] payload, long? size = null) =>
        new(new ReleaseVersion(0, 6, 0), "v0.6.0", "v0.6.0", new Uri("https://example.com/notes"), new Uri("https://example.com/a.zip"),
            size ?? payload.Length, SHA256.HashData(payload));

    private static byte[] Payload(int length) => Enumerable.Range(0, length).Select(i => (byte)(i * 7)).ToArray();

    private string Destination => Path.Combine(_dir.Path, "updates", "download.zip");

    [Fact]
    public async Task Check_ReturnsAvailableForNewerRelease()
    {
        var check = await Client(new FakeHandler((_, _) => Task.FromResult(Respond(HttpStatusCode.OK, FixtureJson()))))
            .CheckAsync(V031, includeTestBuilds: true, CancellationToken.None);

        var available = Assert.IsType<UpdateCheck.Available>(check);
        Assert.Equal("v0.4.1-m5", available.Offer.Tag);
    }

    [Fact]
    public async Task Check_ReturnsUpToDate()
    {
        var check = await Client(new FakeHandler((_, _) => Task.FromResult(Respond(HttpStatusCode.OK, FixtureJson()))))
            .CheckAsync(new ReleaseVersion(0, 4, 1), includeTestBuilds: true, CancellationToken.None);

        Assert.IsType<UpdateCheck.UpToDate>(check);
    }

    [Fact]
    public async Task Check_SendsUserAgentAndAccept()
    {
        HttpRequestMessage? seen = null;
        var handler = new FakeHandler((request, _) =>
        {
            seen = request;
            return Task.FromResult(Respond(HttpStatusCode.OK, "[]"));
        });

        await Client(handler).CheckAsync(V031, includeTestBuilds: true, CancellationToken.None);

        Assert.NotNull(seen);
        Assert.Equal(UpdateClient.DefaultReleasesUri, seen.RequestUri);
        Assert.Equal("LiveWallpaper/0.3.1", seen.Headers.UserAgent.ToString());
        Assert.Equal("application/vnd.github+json", seen.Headers.Accept.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Check_MapsRateLimit(HttpStatusCode status)
    {
        var check = await Client(new FakeHandler((_, _) => Task.FromResult(Respond(status, "{}"))))
            .CheckAsync(V031, includeTestBuilds: true, CancellationToken.None);

        Assert.Equal(UpdateFailure.RateLimited, Assert.IsType<UpdateCheck.Failed>(check).Reason);
    }

    [Fact]
    public async Task Check_MapsNetworkErrorToOffline()
    {
        var check = await Client(new FakeHandler((_, _) => throw new HttpRequestException("no route")))
            .CheckAsync(V031, includeTestBuilds: true, CancellationToken.None);

        Assert.Equal(UpdateFailure.Offline, Assert.IsType<UpdateCheck.Failed>(check).Reason);
    }

    [Fact]
    public async Task Check_MapsApiTimeoutToOffline()
    {
        var handler = new FakeHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return Respond(HttpStatusCode.OK, "[]");
        });

        var check = await Client(handler).CheckAsync(V031, includeTestBuilds: true, CancellationToken.None);

        Assert.Equal(UpdateFailure.Offline, Assert.IsType<UpdateCheck.Failed>(check).Reason);
    }

    [Fact]
    public async Task Check_CallerCancellationPropagates()
    {
        using var cts = new CancellationTokenSource();
        var handler = new FakeHandler(async (_, ct) =>
        {
            await cts.CancelAsync();
            await Task.Delay(Timeout.Infinite, ct);
            return Respond(HttpStatusCode.OK, "[]");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(handler).CheckAsync(V031, includeTestBuilds: true, cts.Token));
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[null]")]
    public async Task Check_MapsJunkToBadResponse(string body)
    {
        var check = await Client(new FakeHandler((_, _) => Task.FromResult(Respond(HttpStatusCode.OK, body))))
            .CheckAsync(V031, includeTestBuilds: true, CancellationToken.None);

        Assert.Equal(UpdateFailure.BadResponse, Assert.IsType<UpdateCheck.Failed>(check).Reason);
    }

    [Fact]
    public async Task Check_Maps500ToBadResponse()
    {
        var check = await Client(new FakeHandler((_, _) => Task.FromResult(Respond(HttpStatusCode.InternalServerError, "oops"))))
            .CheckAsync(V031, includeTestBuilds: true, CancellationToken.None);

        Assert.Equal(UpdateFailure.BadResponse, Assert.IsType<UpdateCheck.Failed>(check).Reason);
    }

    [Fact]
    public async Task Download_WritesVerifiedFileAndReportsProgress()
    {
        var payload = Payload(300_000);
        var progress = new RecordingProgress();

        var result = await Client(Serving(payload)).DownloadAsync(Offer(payload), Destination, progress, CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(payload, await File.ReadAllBytesAsync(Destination, TestContext.Current.CancellationToken));
        Assert.Equal(payload.Length, progress.Values[^1]);
    }

    [Fact]
    public async Task Download_RejectsHashMismatch()
    {
        var payload = Payload(1000);
        var offer = Offer(payload) with { Sha256 = new byte[32] };

        var result = await Client(Serving(payload)).DownloadAsync(offer, Destination, null, CancellationToken.None);

        Assert.Equal(UpdateFailure.Mismatch, result);
        Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task Download_RejectsShortBody()
    {
        var payload = Payload(1000);

        var result = await Client(Serving(payload[..^1])).DownloadAsync(Offer(payload), Destination, null, CancellationToken.None);

        Assert.Equal(UpdateFailure.Mismatch, result);
        Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task Download_RejectsLongerBody()
    {
        var payload = Payload(1000);
        var longer = payload.Concat(Payload(50)).ToArray();

        var result = await Client(Serving(longer)).DownloadAsync(Offer(payload), Destination, null, CancellationToken.None);

        Assert.Equal(UpdateFailure.Mismatch, result);
        Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task Download_RejectsErrorStatus()
    {
        var payload = Payload(1000);
        var handler = new FakeHandler((_, _) => Task.FromResult(Respond(HttpStatusCode.NotFound, "missing")));

        var result = await Client(handler).DownloadAsync(Offer(payload), Destination, null, CancellationToken.None);

        Assert.Equal(UpdateFailure.Offline, result);
        Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task Download_CancelDeletesPartialFile()
    {
        var payload = Payload(1000);
        using var cts = new CancellationTokenSource();
        var handler = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new ChunkedStream(payload, chunk: 10, stallAfter: 50)),
        }));
        var progress = new RecordingProgress(onReport: _ => cts.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(handler).DownloadAsync(Offer(payload), Destination, progress, cts.Token));
        Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task Download_StallMapsToOffline()
    {
        var payload = Payload(1000);
        var handler = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new ChunkedStream(payload, chunk: 10, stallAfter: 50)),
        }));

        var result = await Client(handler).DownloadAsync(Offer(payload), Destination, null, CancellationToken.None);

        Assert.Equal(UpdateFailure.Offline, result);
        Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task Download_MapsNetworkErrorToOffline()
    {
        var result = await Client(new FakeHandler((_, _) => throw new HttpRequestException("reset")))
            .DownloadAsync(Offer(Payload(10)), Destination, null, CancellationToken.None);

        Assert.Equal(UpdateFailure.Offline, result);
        Assert.False(File.Exists(Destination));
    }

    [Fact]
    public void Describe_HasCopyForEveryFailure()
    {
        foreach (var failure in Enum.GetValues<UpdateFailure>())
        {
            Assert.False(string.IsNullOrWhiteSpace(UpdateMessages.Describe(failure, @"C:\Apps\LiveWallpaper")));
        }
        Assert.Contains(@"C:\Apps\LiveWallpaper", UpdateMessages.Describe(UpdateFailure.FolderNotWritable, @"C:\Apps\LiveWallpaper"), StringComparison.Ordinal);
        Assert.Contains(@"C:\Apps\LiveWallpaper", UpdateMessages.Describe(UpdateFailure.RollbackFailed, @"C:\Apps\LiveWallpaper"), StringComparison.Ordinal);
    }

    private static FakeHandler Serving(byte[] body) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }));

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    private sealed class RecordingProgress(Action<long>? onReport = null) : IProgress<long>
    {
        public List<long> Values { get; } = [];

        public void Report(long value)
        {
            Values.Add(value);
            onReport?.Invoke(value);
        }
    }

    /// <summary>Returns <paramref name="chunk"/> bytes per read, then blocks forever once <paramref name="stallAfter"/> bytes were sent.</summary>
    private sealed class ChunkedStream(byte[] data, int chunk, int stallAfter) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position >= stallAfter)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            var count = Math.Min(Math.Min(chunk, buffer.Length), data.Length - _position);
            data.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
