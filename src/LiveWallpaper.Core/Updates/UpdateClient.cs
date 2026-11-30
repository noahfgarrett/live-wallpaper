using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using LiveWallpaper.Core.Diagnostics;

namespace LiveWallpaper.Core.Updates;

/// <summary>The result of asking GitHub for a newer build.</summary>
public abstract record UpdateCheck
{
    private UpdateCheck()
    {
    }

    public sealed record UpToDate : UpdateCheck;

    public sealed record Available(UpdateOffer Offer) : UpdateCheck;

    public sealed record Failed(UpdateFailure Reason) : UpdateCheck;
}

/// <summary>Talks to GitHub: lists releases, and downloads a release zip while verifying its size and SHA-256.</summary>
public sealed class UpdateClient(HttpClient http, Uri releasesUri, TimeSpan? apiTimeout = null, TimeSpan? stallTimeout = null)
{
    public static readonly Uri DefaultReleasesUri = new("https://api.github.com/repos/noahfgarrett/live-wallpaper/releases?per_page=30");

    private const int BufferBytes = 81920;
    private readonly TimeSpan _apiTimeout = apiTimeout ?? TimeSpan.FromSeconds(15);
    private readonly TimeSpan _stallTimeout = stallTimeout ?? TimeSpan.FromSeconds(30);

    /// <summary>An HttpClient with the headers GitHub requires. It has no overall timeout; the client applies its own.</summary>
    public static HttpClient CreateHttpClient(ReleaseVersion running, HttpMessageHandler? handler = null)
    {
        var client = new HttpClient(handler ?? new HttpClientHandler(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LiveWallpaper", running.ToString()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    /// <summary>Lists releases and picks the one to offer. Only the caller's cancellation throws; everything else is a result.</summary>
    public async Task<UpdateCheck> CheckAsync(ReleaseVersion running, bool includeTestBuilds, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_apiTimeout);
        try
        {
            using var response = await http.GetAsync(releasesUri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return Fail(UpdateFailure.RateLimited, $"status={(int)response.StatusCode}");
            }
            if (!response.IsSuccessStatusCode)
            {
                return Fail(UpdateFailure.BadResponse, $"status={(int)response.StatusCode}");
            }
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var releases = await JsonSerializer.DeserializeAsync(body, UpdateJsonContext.Default.IReadOnlyListGitHubRelease, timeout.Token).ConfigureAwait(false);
            if (releases is null || releases.Any(r => r is null))
            {
                return Fail(UpdateFailure.BadResponse, "reason=null");
            }
            var offer = UpdateSelector.Pick(releases, running, includeTestBuilds);
            Log.Info("update", $"event=checked running={running} offered={offer?.Tag ?? "none"} testBuilds={includeTestBuilds}");
            return offer is null ? new UpdateCheck.UpToDate() : new UpdateCheck.Available(offer);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Fail(UpdateFailure.Offline, "reason=timeout");
        }
        catch (HttpRequestException ex)
        {
            return Fail(UpdateFailure.Offline, $"reason=network error={ex.HttpRequestError}");
        }
        catch (IOException)
        {
            return Fail(UpdateFailure.Offline, "reason=io");
        }
        catch (JsonException)
        {
            return Fail(UpdateFailure.BadResponse, "reason=json");
        }
    }

    /// <summary>
    /// Downloads <paramref name="offer"/> to <paramref name="destinationPath"/> and verifies it. Null means downloaded and verified;
    /// on any failure or cancellation the file is deleted. Only the caller's cancellation throws.
    /// </summary>
    public async Task<UpdateFailure?> DownloadAsync(UpdateOffer offer, string destinationPath, IProgress<long>? progress, CancellationToken ct)
    {
        UpdateFailure? result;
        try
        {
            result = await DownloadCoreAsync(offer, destinationPath, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDelete(destinationPath);
            Log.Info("update", "event=download-cancelled");
            throw;
        }
        catch (OperationCanceledException)
        {
            result = UpdateFailure.Offline;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            result = UpdateFailure.Offline;
        }
        if (result is { } failure)
        {
            TryDelete(destinationPath);
            Log.Info("update", $"event=download-failed reason={failure}");
        }
        return result;
    }

    private async Task<UpdateFailure?> DownloadCoreAsync(UpdateOffer offer, string destinationPath, IProgress<long>? progress, CancellationToken ct)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(_stallTimeout);
        using var response = await http.GetAsync(offer.DownloadUri, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return UpdateFailure.Offline;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferBytes];
        long total = 0;
        await using (var body = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false))
        await using (var file = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferBytes, useAsync: true))
        {
            while (true)
            {
                stall.CancelAfter(_stallTimeout);
                var read = await body.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }
                total += read;
                if (total > offer.Size)
                {
                    return UpdateFailure.Mismatch;
                }
                hash.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                progress?.Report(total);
            }
        }
        if (total != offer.Size || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), offer.Sha256))
        {
            return UpdateFailure.Mismatch;
        }
        Log.Info("update", $"event=downloaded tag={offer.Tag} bytes={total}");
        return null;
    }

    private static UpdateCheck Fail(UpdateFailure reason, string detail)
    {
        Log.Info("update", $"event=check-failed failure={reason} {detail}");
        return new UpdateCheck.Failed(reason);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("update", "event=delete-download-failed", ex);
        }
    }
}
