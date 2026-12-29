using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Infrastructure.Tts;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Infrastructure;

/* File Structure:
        - HttpModelDownloaderTests (Class)
            - TestTimeout
            - RetryTestTimeout
            - _pathProvider
            - _destinationFolder
            - HttpModelDownloaderTests()
            - DownloadModelAsync_FreshSingleFile_DownloadsAtomicallyAndReports100()
            - DownloadModelAsync_FreshMultiFile_DownloadsAllFilesAtomicallyAndReports100()
            - DownloadModelAsync_WhenHeadFails_FallsBackToGetProbeAndDownloadsCleanly()
            - DownloadModelAsync_WhenGetProbeFailsWithContentLength_IgnoresProbeLengthAndSucceeds()
            - DownloadModelAsync_WhenFileAlreadyComplete_SkipsDownloadGetAndReports100()
            - DownloadModelAsync_WhenExistingFileIsEmptyAndRemoteLengthUnknown_RedownloadsFile()
            - DownloadModelAsync_WhenExistingFileSizeDiffers_RedownloadsAndOverwrites()
            - DownloadModelAsync_WhenExistingFileNonEmptyAndRemoteLengthUnknown_SkipsDownload()
            - DownloadModelAsync_WhenExistingFileHasMatchingSizeButWrongChecksum_RedownloadsAndOverwrites()
            - DownloadModelAsync_MultiFileWithFirstAlreadyComplete_ReportsAccurateIntermediateProgress()
            - DownloadModelAsync_MultiChunkDownload_ThrottlesProgressReportsAndReportsIntermediatePercentages()
            - DownloadModelAsync_WithUnknownTotalLength_SkipsIntermediateReportsAndReports100()
            - DownloadModelAsync_WithExistingPartialFile_ResumesWithRangeAndAppendsBytes()
            - DownloadModelAsync_ResumedPartialFile_IncludesExistingBytesInIntermediateProgress()
            - DownloadModelAsync_ResumedPartialFileRetryAfterStreamFailure_DoesNotDoubleCountExistingBytes()
            - DownloadModelAsync_WhenServerIgnoresRangeAndReturns200_OverwritesPartialFile()
            - DownloadModelAsync_WhenServerIgnoresRangeAndTruncatesWithoutResponseContentLength_ReturnsFailure()
            - DownloadModelAsync_WhenRangeReturns416_DeletesStalePartAndRestartsFromByte0()
            - DownloadModelAsync_When416WithNoPartFile_FailsWithoutRetrying()
            - DownloadModelAsync_WhenTwoConsecutive416Responses_StopsAfterOneReset()
            - DownloadModelAsync_When416OccursAfterTwoTransientErrors_StillResetsAndRetriesFromZero()
            - DownloadModelAsync_WhenServerReturnsTransientStatus_RetriesAndSucceeds(HttpStatusCode statusCode)
            - DownloadModelAsync_WhenTransient503ExhaustsRetries_PreservesPartAndReturnsFailure()
            - DownloadModelAsync_WhenServerReturnsBadRequest_CleansUpPartWithoutRetrying()
            - DownloadModelAsync_WhenServerReturnsNotFound_CleansUpPartAndReturnsFailure()
            - DownloadModelAsync_WhenHttpRequestExceptionExhaustsRetries_ReturnsNetworkErrorFailure()
            - DownloadModelAsync_WhenIoExceptionOccursMidStream_RetriesAndSucceeds()
            - DownloadModelAsync_WhenIoExceptionExhaustsRetries_ReturnsFailureAfterThreeAttempts()
            - DownloadModelAsync_WhenUnexpectedExceptionOccurs_ReturnsGenericFailure()
            - DownloadModelAsync_WithValidChecksum_SucceedsAndMovesFinalFile()
            - DownloadModelAsync_WithMismatchedChecksum_DeletesPartAndReturnsFailure()
            - DownloadModelAsync_WithInvalidManifestFileName_RejectsBeforeAnyHttpRequest(string fileName)
            - DownloadModelAsync_WithBackslashPathTraversal_RejectsManifestPath()
            - DownloadModelAsync_WhenCanceledMidDownload_ReturnsCanceledFailureAndPreservesPartFile()
            - DownloadModelAsync_WhenCanceledDuringHeadProbe_ReturnsCanceledWithoutGetProbe()
            - DownloadModelAsync_WhenCanceledDuringGetProbe_ReturnsCanceledWithoutDownloadGet()
            - DownloadModelAsync_WhenResponseStreamTruncatesBeforeContentLength_ReturnsFailure()
            - DownloadModelAsync_WhenGetOmitsContentLengthAndTruncatesBelowHeadLength_DeletesPartAndFails()
            - DownloadModelAsync_ResumedPartialWithoutGetContentLength_TruncatedFailsAndDeletesPart()
            - DownloadModelAsync_ResumedPartialWithoutGetContentLength_MatchingHeadLengthSucceeds()
            - CreateModel(Dictionary<string, string> files, IReadOnlyDictionary<string, string>? checksums) : ModelMetadata
            - CreateBytes(int length, byte seed) : byte[]
            - ComputeSha256Hex(byte[] data) : string
            - Dispose() : void
            - StubHttpMessageHandler (Class)
                - _handler
                - StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
                - SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) : Task<HttpResponseMessage>
            - RecordingProgress (Class)
                - _lock
                - _values
                - Values
                - Report(double value) : void
            - CancelingReadStream (Class)
                - _firstChunk
                - _cts
                - _emittedFirstChunk
                - CanRead
                - CanSeek
                - CanWrite
                - Length
                - Position
                - Read(byte[] buffer, int offset, int count) : int
                - ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) : ValueTask<int>
                - Flush() : void
                - Seek(long offset, SeekOrigin origin) : long
                - SetLength(long value) : void
                - Write(byte[] buffer, int offset, int count) : void
            - ChunkedReadStream (Class)
                - _steps
                - _useSpinWaitForShortDelays
                - _index
                - CanRead
                - CanSeek
                - CanWrite
                - Length
                - Position
                - ChunkedReadStream((byte[]? Data, int DelayMs, Exception? Fault)[] steps, bool useSpinWaitForShortDelays)
                - Read(byte[] buffer, int offset, int count) : int
                - ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) : ValueTask<int>
                - Flush() : void
                - Seek(long offset, SeekOrigin origin) : long
                - SetLength(long value) : void
                - Write(byte[] buffer, int offset, int count) : void
            - TruncatedHttpContent (Class)
                - _advertisedLength
                - _actualBytes
                - TruncatedHttpContent(long advertisedLength, byte[] actualBytes)
                - SerializeToStreamAsync(Stream stream, TransportContext? context) : Task
                - TryComputeLength(out long length) : bool
                - CreateContentReadStreamAsync() : Task<Stream>
*/

/* Unit tests for HttpModelDownloader covering atomic writes, resume, retries, checksums, path safety, and truncation */
public sealed class HttpModelDownloaderTests : IDisposable
{
    /* Shared deadline applied to all async assertions to prevent hangs */
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    /* Extended deadline for tests that intentionally exhaust 3-attempt exponential backoff (500ms + 2000ms) */
    private static readonly TimeSpan RetryTestTimeout = TimeSpan.FromSeconds(10);

    /* Temporary directory provider isolated to each test instance */
    private readonly TestPathProvider _pathProvider = new();

    /* Per-test destination directory inside TestPathProvider root */
    private readonly string _destinationFolder;

    /* Initializes a fresh isolated models folder for each test */
    public HttpModelDownloaderTests()
    {
        _destinationFolder = Path.Combine(_pathProvider.GetModelsDirectory().Value!, "test-model");
    }

    /* Verifies a fresh single-file download probes via HEAD, fetches via GET, renames .part atomically, and reports 100% */
    [Fact]
    public async Task DownloadModelAsync_FreshSingleFile_DownloadsAtomicallyAndReports100()
    {
        // Arrange
        byte[] payload = CreateBytes(2048, 0x17);
        var methods = new List<HttpMethod>();
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            methods.Add(req.Method);
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = payload.Length;
                return Task.FromResult(head);
            }

            var get = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            get.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(get);
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        var progress = new RecordingProgress();
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, progress, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { HttpMethod.Head, HttpMethod.Get }, methods);
        Assert.True(File.Exists(finalPath));
        Assert.False(File.Exists(finalPath + ".part"));
        Assert.Equal(payload, await File.ReadAllBytesAsync(finalPath));
        Assert.NotEmpty(progress.Values);
        Assert.Equal(100.0, progress.Values[^1]);
    }

    /* Verifies multi-file downloads persist every file atomically with no leftover .part files and report 100% */
    [Fact]
    public async Task DownloadModelAsync_FreshMultiFile_DownloadsAllFilesAtomicallyAndReports100()
    {
        // Arrange
        byte[] modelBytes = CreateBytes(1024, 0x21);
        byte[] voicesBytes = CreateBytes(512, 0x33);
        var files = new Dictionary<string, byte[]>
        {
            ["https://example.test/model.onnx"] = modelBytes,
            ["https://example.test/voices.json"] = voicesBytes
        };

        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.ToString();
            byte[] data = files[url];
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = data.Length;
                return Task.FromResult(head);
            }

            var get = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(data)
            };
            get.Content.Headers.ContentLength = data.Length;
            return Task.FromResult(get);
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        var progress = new RecordingProgress();
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx",
            ["voices.json"] = "https://example.test/voices.json"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, progress, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        string modelPath = Path.Combine(_destinationFolder, "model.onnx");
        string voicesPath = Path.Combine(_destinationFolder, "voices.json");
        Assert.True(result.IsSuccess);
        Assert.Equal(modelBytes, await File.ReadAllBytesAsync(modelPath));
        Assert.Equal(voicesBytes, await File.ReadAllBytesAsync(voicesPath));
        Assert.False(File.Exists(modelPath + ".part"));
        Assert.False(File.Exists(voicesPath + ".part"));
        Assert.NotEmpty(progress.Values);
        Assert.Equal(100.0, progress.Values[^1]);
    }

    /* Verifies a failing HEAD probe falls back to a header-only GET probe and still downloads cleanly */
    [Fact]
    public async Task DownloadModelAsync_WhenHeadFails_FallsBackToGetProbeAndDownloadsCleanly()
    {
        // Arrange
        byte[] payload = CreateBytes(768, 0x44);
        var methods = new List<HttpMethod>();
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            methods.Add(req.Method);
            if (req.Method == HttpMethod.Head)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.MethodNotAllowed));

            var get = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            get.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(get);
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        var progress = new RecordingProgress();
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, progress, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { HttpMethod.Head, HttpMethod.Get, HttpMethod.Get }, methods);
        Assert.Equal(payload, await File.ReadAllBytesAsync(finalPath));
        Assert.False(File.Exists(finalPath + ".part"));
        Assert.Equal(100.0, progress.Values[^1]);
    }

    /* Verifies a non-2xx GET probe response does not pollute expected remote length from its Content-Length header */
    [Fact]
    public async Task DownloadModelAsync_WhenGetProbeFailsWithContentLength_IgnoresProbeLengthAndSucceeds()
    {
        // Arrange
        byte[] payload = CreateBytes(256, 0x47);
        int getCount = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.MethodNotAllowed));

            getCount++;
            if (getCount == 1)
            {
                var failedProbe = new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new ByteArrayContent([])
                };
                failedProbe.Content.Headers.ContentLength = 9999;
                return Task.FromResult(failedProbe);
            }

            var get = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            get.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(get);
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        Assert.True(result.IsSuccess);
        Assert.Equal(2, getCount);
        Assert.Equal(payload, await File.ReadAllBytesAsync(finalPath));
    }

    /* Verifies an already-complete file matching remote size and SHA-256 skips GET and reports 100% */
    [Fact]
    public async Task DownloadModelAsync_WhenFileAlreadyComplete_SkipsDownloadGetAndReports100()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        byte[] existing = CreateBytes(1024, 0x55);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        await File.WriteAllBytesAsync(finalPath, existing);
        string expectedHash = ComputeSha256Hex(existing);

        int headCount = 0;
        int getCount = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                headCount++;
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = existing.Length;
                return Task.FromResult(head);
            }

            getCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        var progress = new RecordingProgress();
        ModelMetadata model = CreateModel(
            new Dictionary<string, string> { ["model.onnx"] = "https://example.test/model.onnx" },
            new Dictionary<string, string> { ["model.onnx"] = expectedHash });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, progress, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, headCount);
        Assert.Equal(0, getCount);
        Assert.Equal(existing, await File.ReadAllBytesAsync(finalPath));
        Assert.Equal(new[] { 100.0 }, progress.Values);
    }

    /* Verifies an existing 0-byte file is never skipped even when remote Content-Length is unknown */
    [Fact]
    public async Task DownloadModelAsync_WhenExistingFileIsEmptyAndRemoteLengthUnknown_RedownloadsFile()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        byte[] payload = CreateBytes(300, 0x56);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        await File.WriteAllBytesAsync(finalPath, []);

        int getCount = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ChunkedReadStream([])) });

            getCount++;
            if (getCount == 1)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ChunkedReadStream([])) });

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ChunkedReadStream([(payload, 0, null)])) });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(2, getCount);
        Assert.Equal(payload, await File.ReadAllBytesAsync(finalPath));
    }

    /* Verifies an existing file whose size differs from remote Content-Length is re-downloaded and overwritten */
    [Fact]
    public async Task DownloadModelAsync_WhenExistingFileSizeDiffers_RedownloadsAndOverwrites()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        byte[] payload = CreateBytes(500, 0x57);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        await File.WriteAllBytesAsync(finalPath, CreateBytes(200, 0xEE));

        int getCount = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = payload.Length;
                return Task.FromResult(head);
            }

            getCount++;
            var get = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            get.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(get);
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, getCount);
        Assert.Equal(payload, await File.ReadAllBytesAsync(finalPath));
    }

    /* Verifies an existing non-empty file is skipped when both HEAD and GET probes omit Content-Length and no checksum is specified */
    [Fact]
    public async Task DownloadModelAsync_WhenExistingFileNonEmptyAndRemoteLengthUnknown_SkipsDownload()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        byte[] existing = CreateBytes(500, 0x58);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        await File.WriteAllBytesAsync(finalPath, existing);

        int getCount = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ChunkedReadStream([])) });

            getCount++;
            if (getCount == 1)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ChunkedReadStream([])) });

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        var progress = new RecordingProgress();
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, progress, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, getCount);
        Assert.Equal(existing, await File.ReadAllBytesAsync(finalPath));
        Assert.Equal(new[] { 100.0 }, progress.Values);
    }

    /* Verifies an existing file with matching size but wrong SHA-256 is re-downloaded and overwritten */
    [Fact]
    public async Task DownloadModelAsync_WhenExistingFileHasMatchingSizeButWrongChecksum_RedownloadsAndOverwrites()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        byte[] payload = CreateBytes(500, 0x59);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        await File.WriteAllBytesAsync(finalPath, CreateBytes(500, 0xFF));
        string expectedHash = ComputeSha256Hex(payload);

        int getCount = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = payload.Length;
                return Task.FromResult(head);
            }

            getCount++;
            var get = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            get.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(get);
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(
            new Dictionary<string, string> { ["model.onnx"] = "https://example.test/model.onnx" },
            new Dictionary<string, string> { ["model.onnx"] = expectedHash });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, getCount);
        Assert.Equal(payload, await File.ReadAllBytesAsync(finalPath));
    }

    /* Verifies multi-file progress includes already-complete files in both totalExpectedBytes and totalDownloaded */
    [Fact]
    public async Task DownloadModelAsync_MultiFileWithFirstAlreadyComplete_ReportsAccurateIntermediateProgress()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        byte[] existingFirst = CreateBytes(500, 0x5A);
        byte[] secondPayload = CreateBytes(500, 0x5B);
        await File.WriteAllBytesAsync(Path.Combine(_destinationFolder, "a.onnx"), existingFirst);

        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = 500;
                return Task.FromResult(head);
            }

            var content = new StreamContent(new ChunkedReadStream(
            [
                (secondPayload[..250], 0, null),
                (secondPayload[250..], 75, null)
            ]));
            content.Headers.ContentLength = secondPayload.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        var progress = new RecordingProgress();
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["a.onnx"] = "https://example.test/a.onnx",
            ["b.onnx"] = "https://example.test/b.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, progress, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(existingFirst, await File.ReadAllBytesAsync(Path.Combine(_destinationFolder, "a.onnx")));
        Assert.Equal(secondPayload, await File.ReadAllBytesAsync(Path.Combine(_destinationFolder, "b.onnx")));
        Assert.Contains(progress.Values, p => p == 75.0);
        Assert.Equal(100.0, progress.Values[^1]);
    }

    /* Verifies progress reports are throttled within 50ms, emit accurate intermediate percentages, and finish at 100% */
    [Fact]
    public async Task DownloadModelAsync_MultiChunkDownload_ThrottlesProgressReportsAndReportsIntermediatePercentages()
    {
        // Arrange
        byte[] payload = CreateBytes(1000, 0x5C);
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = payload.Length;
                return Task.FromResult(head);
            }

            var content = new StreamContent(new ChunkedReadStream(
            [
                (payload[..250], 0, null),
                (payload[250..300], 0, null),
                (payload[300..350], 0, null),
                (payload[350..400], 0, null),
                (payload[400..450], 0, null),
                (payload[450..500], 0, null),
                (payload[500..750], 100, null),
                (payload[750..], 0, null)
            ]));
            content.Headers.ContentLength = payload.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        var progress = new RecordingProgress();
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, progress, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(_destinationFolder, "model.onnx")));
        Assert.NotEmpty(progress.Values);
        Assert.Equal(25.0, progress.Values[0]);
        Assert.Contains(75.0, progress.Values);
        Assert.Equal(100.0, progress.Values[^1]);
        Assert.True(progress.Values.Count < 8, $"Expected rapid chunks to be throttled, got [{string.Join(", ", progress.Values)}].");
        for (int i = 0; i < progress.Values.Count; i++)
        {
            Assert.InRange(progress.Values[i], 0.0, 100.0);
            if (i > 0)
                Assert.True(progress.Values[i] >= progress.Values[i - 1], "Progress values must be monotonically non-decreasing.");
        }
    }

    /* Verifies unknown total length skips intermediate percentage reports and still emits 100% on completion */
    [Fact]
    public async Task DownloadModelAsync_WithUnknownTotalLength_SkipsIntermediateReportsAndReports100()
    {
        // Arrange
        byte[] payload = CreateBytes(500, 0x5D);
        int getCount = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ChunkedReadStream([])) });

            getCount++;
            if (getCount == 1)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ChunkedReadStream([])) });

            var content = new StreamContent(new ChunkedReadStream(
            [
                (payload[..250], 0, null),
                (payload[250..], 75, null)
            ]));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        var progress = new RecordingProgress();
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, progress, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(_destinationFolder, "model.onnx")));
        Assert.Equal(new[] { 100.0 }, progress.Values);
    }

    /* Verifies an existing .part file sends Range: bytes=N- and appends 206 PartialContent bytes to produce the full file */
    [Fact]
    public async Task DownloadModelAsync_WithExistingPartialFile_ResumesWithRangeAndAppendsBytes()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        byte[] fullPayload = CreateBytes(1000, 0x61);
        byte[] firstPart = fullPayload[..400];
        byte[] secondPart = fullPayload[400..];
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        string partPath = finalPath + ".part";
        await File.WriteAllBytesAsync(partPath, firstPart);

        RangeHeaderValue? capturedRange = null;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = fullPayload.Length;
                return Task.FromResult(head);
            }

            capturedRange = req.Headers.Range;
            var partial = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(secondPart)
            };
            partial.Content.Headers.ContentLength = secondPart.Length;
            partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(
                firstPart.Length,
                fullPayload.Length - 1,
                fullPayload.Length);
            return Task.FromResult(partial);
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        var progress = new RecordingProgress();
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, progress, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.NotNull(capturedRange);
        Assert.Equal("bytes", capturedRange.Unit);
        RangeItemHeaderValue rangeItem = Assert.Single(capturedRange.Ranges);
        Assert.Equal((long?)firstPart.Length, rangeItem.From);
        Assert.Null(rangeItem.To);
        Assert.Equal(fullPayload, await File.ReadAllBytesAsync(finalPath));
        Assert.False(File.Exists(partPath));
        Assert.Equal(100.0, progress.Values[^1]);
    }

    /* Verifies resumed 206 downloads include existing .part bytes in intermediate progress accounting on attempt 1 */
    [Fact]
    public async Task DownloadModelAsync_ResumedPartialFile_IncludesExistingBytesInIntermediateProgress()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        byte[] fullPayload = CreateBytes(1000, 0x62);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        await File.WriteAllBytesAsync(finalPath + ".part", fullPayload[..400]);

        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = fullPayload.Length;
                return Task.FromResult(head);
            }

            var content = new StreamContent(new ChunkedReadStream(
            [
                (fullPayload[400..500], 0, null),
                (fullPayload[500..], 75, null)
            ]));
            content.Headers.ContentLength = 600;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        var progress = new RecordingProgress();
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, progress, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(fullPayload, await File.ReadAllBytesAsync(finalPath));
        Assert.Equal(50.0, progress.Values[0]);
        Assert.Equal(100.0, progress.Values[^1]);
    }

    /* Verifies retrying a resumed 206 download after an attempt-1 stream failure does not double-count existing .part bytes */
    [Fact]
    public async Task DownloadModelAsync_ResumedPartialFileRetryAfterStreamFailure_DoesNotDoubleCountExistingBytes()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        byte[] fullPayload = CreateBytes(1000, 0x63);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        await File.WriteAllBytesAsync(finalPath + ".part", fullPayload[..400]);

        int getAttempts = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = fullPayload.Length;
                return Task.FromResult(head);
            }

            getAttempts++;
            if (getAttempts == 1)
            {
                var failingContent = new StreamContent(new ChunkedReadStream(
                [
                    (null, 0, new HttpRequestException("Mid-stream drop"))
                ]));
                failingContent.Headers.ContentLength = 600;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = failingContent });
            }

            var content = new StreamContent(new ChunkedReadStream(
            [
                (fullPayload[400..500], 0, null),
                (fullPayload[500..], 75, null)
            ]));
            content.Headers.ContentLength = 600;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        var progress = new RecordingProgress();
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, progress, CancellationToken.None)
            .WaitAsync(RetryTestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(2, getAttempts);
        Assert.Equal(fullPayload, await File.ReadAllBytesAsync(finalPath));
        Assert.Equal(50.0, progress.Values[0]);
        Assert.Equal(100.0, progress.Values[^1]);
    }

    /* Verifies a 200 OK response when .part exists overwrites the stale file instead of appending */
    [Fact]
    public async Task DownloadModelAsync_WhenServerIgnoresRangeAndReturns200_OverwritesPartialFile()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        byte[] fullPayload = CreateBytes(1000, 0x64);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        await File.WriteAllBytesAsync(finalPath + ".part", CreateBytes(400, 0xEE));

        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = fullPayload.Length;
                return Task.FromResult(head);
            }

            var content = new StreamContent(new ChunkedReadStream(
            [
                (fullPayload[..100], 0, null),
                (fullPayload[100..], 75, null)
            ]));
            content.Headers.ContentLength = fullPayload.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        var progress = new RecordingProgress();
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, progress, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(fullPayload, await File.ReadAllBytesAsync(finalPath));
        Assert.Equal(10.0, progress.Values[0]);
        Assert.Equal(100.0, progress.Values[^1]);
    }

    /* Verifies a non-resumed 200 OK truncation without Content-Length does not count stale .part bytes toward expectedRemoteLength */
    [Fact]
    public async Task DownloadModelAsync_WhenServerIgnoresRangeAndTruncatesWithoutResponseContentLength_ReturnsFailure()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        string partPath = finalPath + ".part";
        await File.WriteAllBytesAsync(partPath, CreateBytes(900, 0xEE));

        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = 1000;
                return Task.FromResult(head);
            }

            var content = new StreamContent(new ChunkedReadStream([(CreateBytes(100, 0x65), 0, null)]));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("Incomplete download", result.ErrorMessage);
        Assert.False(File.Exists(partPath));
        Assert.False(File.Exists(finalPath));
    }

    /* Verifies a 416 response on a stale .part file deletes the temp file and restarts cleanly from byte 0 */
    [Fact]
    public async Task DownloadModelAsync_WhenRangeReturns416_DeletesStalePartAndRestartsFromByte0()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        byte[] fullPayload = CreateBytes(300, 0x72);
        byte[] stalePart = CreateBytes(500, 0xEE);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        string partPath = finalPath + ".part";
        await File.WriteAllBytesAsync(partPath, stalePart);

        var observedRanges = new List<long?>();
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = fullPayload.Length;
                return Task.FromResult(head);
            }

            long? from = req.Headers.Range?.Ranges.FirstOrDefault()?.From;
            observedRanges.Add(from);
            if (from.HasValue)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));

            var get = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fullPayload)
            };
            get.Content.Headers.ContentLength = fullPayload.Length;
            return Task.FromResult(get);
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(new long?[] { stalePart.Length, null }, observedRanges);
        Assert.Equal(fullPayload, await File.ReadAllBytesAsync(finalPath));
        Assert.False(File.Exists(partPath));
    }

    /* Verifies a 416 response when no .part file exists fails immediately without retrying */
    [Fact]
    public async Task DownloadModelAsync_When416WithNoPartFile_FailsWithoutRetrying()
    {
        // Arrange
        int getAttempts = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = 300;
                return Task.FromResult(head);
            }

            getAttempts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(1, getAttempts);
        Assert.Contains("416", result.ErrorMessage);
    }

    /* Verifies two consecutive 416 responses stop after one reset instead of looping indefinitely */
    [Fact]
    public async Task DownloadModelAsync_WhenTwoConsecutive416Responses_StopsAfterOneReset()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        string partPath = finalPath + ".part";
        await File.WriteAllBytesAsync(partPath, CreateBytes(64, 0xEE));

        int getAttempts = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = 300;
                return Task.FromResult(head);
            }

            getAttempts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(2, getAttempts);
        Assert.False(File.Exists(partPath));
        Assert.Contains("416", result.ErrorMessage);
    }

    /* Verifies an HTTP 416 range reset after transient failures retries from byte 0 without burning an attempt */
    [Fact]
    public async Task DownloadModelAsync_When416OccursAfterTwoTransientErrors_StillResetsAndRetriesFromZero()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        byte[] fullPayload = CreateBytes(300, 0x73);
        byte[] stalePart = CreateBytes(500, 0xEE);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        string partPath = finalPath + ".part";
        await File.WriteAllBytesAsync(partPath, stalePart);

        int getAttempts = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = fullPayload.Length;
                return Task.FromResult(head);
            }

            getAttempts++;
            if (getAttempts <= 2)
                throw new HttpRequestException($"Transient error {getAttempts}");

            if (getAttempts == 3)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));

            var get = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fullPayload)
            };
            get.Content.Headers.ContentLength = fullPayload.Length;
            return Task.FromResult(get);
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(4, getAttempts);
        Assert.Equal(fullPayload, await File.ReadAllBytesAsync(finalPath));
        Assert.False(File.Exists(partPath));
    }

    /* Verifies transient 500, 503, and 429 responses retry once and succeed */
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task DownloadModelAsync_WhenServerReturnsTransientStatus_RetriesAndSucceeds(HttpStatusCode statusCode)
    {
        // Arrange
        byte[] payload = CreateBytes(256, 0x19);
        int getAttempts = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = payload.Length;
                return Task.FromResult(head);
            }

            getAttempts++;
            if (getAttempts == 1)
                return Task.FromResult(new HttpResponseMessage(statusCode));

            var get = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            get.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(get);
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        Assert.True(result.IsSuccess);
        Assert.Equal(2, getAttempts);
        Assert.Equal(payload, await File.ReadAllBytesAsync(finalPath));
        Assert.False(File.Exists(finalPath + ".part"));
    }

    /* Verifies exhausting all 3 retries on 503 preserves the .part file and reports status 503 */
    [Fact]
    public async Task DownloadModelAsync_WhenTransient503ExhaustsRetries_PreservesPartAndReturnsFailure()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        string partPath = finalPath + ".part";
        byte[] existingPart = CreateBytes(64, 0xAB);
        await File.WriteAllBytesAsync(partPath, existingPart);

        int getAttempts = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = 512;
                return Task.FromResult(head);
            }

            getAttempts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { ReasonPhrase = "Unavailable" });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(RetryTestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(3, getAttempts);
        Assert.Contains("503", result.ErrorMessage);
        Assert.True(File.Exists(partPath));
        Assert.Equal(existingPart, await File.ReadAllBytesAsync(partPath));
    }

    /* Verifies 400 BadRequest deletes any .part file and fails immediately without retrying */
    [Fact]
    public async Task DownloadModelAsync_WhenServerReturnsBadRequest_CleansUpPartWithoutRetrying()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        string finalPath = Path.Combine(_destinationFolder, "bad.onnx");
        string partPath = finalPath + ".part";
        await File.WriteAllBytesAsync(partPath, CreateBytes(64, 0xBC));

        int getAttempts = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = 512;
                return Task.FromResult(head);
            }

            getAttempts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { ReasonPhrase = "Bad Request" });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["bad.onnx"] = "https://example.test/bad.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(1, getAttempts);
        Assert.Contains("400", result.ErrorMessage);
        Assert.False(File.Exists(partPath));
    }

    /* Verifies a non-transient 404 response cleans up any .part file and returns Result.Failure */
    [Fact]
    public async Task DownloadModelAsync_WhenServerReturnsNotFound_CleansUpPartAndReturnsFailure()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        string finalPath = Path.Combine(_destinationFolder, "missing.onnx");
        string partPath = finalPath + ".part";
        await File.WriteAllBytesAsync(partPath, CreateBytes(64, 0xAA));

        using var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { ReasonPhrase = "Not Found" }));
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["missing.onnx"] = "https://example.test/missing.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("404", result.ErrorMessage);
        Assert.Contains("missing.onnx", result.ErrorMessage);
        Assert.False(File.Exists(partPath));
        Assert.False(File.Exists(finalPath));
    }

    /* Verifies exhausting all 3 HttpRequestException retries returns a network error failure */
    [Fact]
    public async Task DownloadModelAsync_WhenHttpRequestExceptionExhaustsRetries_ReturnsNetworkErrorFailure()
    {
        // Arrange
        int getAttempts = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = 256;
                return Task.FromResult(head);
            }

            getAttempts++;
            throw new HttpRequestException($"Connection reset {getAttempts}");
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(RetryTestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(3, getAttempts);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("Network error while downloading model:", result.ErrorMessage);
    }

    /* Verifies a mid-stream IOException retries and succeeds on the subsequent attempt */
    [Fact]
    public async Task DownloadModelAsync_WhenIoExceptionOccursMidStream_RetriesAndSucceeds()
    {
        // Arrange
        byte[] payload = CreateBytes(256, 0x6A);
        int getAttempts = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = payload.Length;
                return Task.FromResult(head);
            }

            getAttempts++;
            if (getAttempts == 1)
            {
                var failingContent = new StreamContent(new ChunkedReadStream([(null, 0, new IOException("Transient disk error"))]));
                failingContent.Headers.ContentLength = payload.Length;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = failingContent });
            }

            var get = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            get.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(get);
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(RetryTestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(2, getAttempts);
        Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(_destinationFolder, "model.onnx")));
    }

    /* Verifies exhausting all 3 IOException retries returns failure referencing the attempt count */
    [Fact]
    public async Task DownloadModelAsync_WhenIoExceptionExhaustsRetries_ReturnsFailureAfterThreeAttempts()
    {
        // Arrange
        int getAttempts = 0;
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = 256;
                return Task.FromResult(head);
            }

            getAttempts++;
            var failingContent = new StreamContent(new ChunkedReadStream([(null, 0, new IOException("Persistent disk error"))]));
            failingContent.Headers.ContentLength = 256;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = failingContent });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(RetryTestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(3, getAttempts);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("Failed to download model files:", result.ErrorMessage);
        Assert.Contains("Persistent disk error", result.ErrorMessage);
    }

    /* Verifies unexpected non-HTTP exceptions return the generic download failure message */
    [Fact]
    public async Task DownloadModelAsync_WhenUnexpectedExceptionOccurs_ReturnsGenericFailure()
    {
        // Arrange
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = 256;
                return Task.FromResult(head);
            }

            throw new InvalidOperationException("Unexpected failure");
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("Failed to download model files:", result.ErrorMessage);
    }

    /* Verifies a matching SHA-256 digest (case-insensitive) succeeds and promotes .part to the final file */
    [Fact]
    public async Task DownloadModelAsync_WithValidChecksum_SucceedsAndMovesFinalFile()
    {
        // Arrange
        byte[] payload = CreateBytes(512, 0x88);
        string expectedLowerHex = ComputeSha256Hex(payload).ToLowerInvariant();
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = payload.Length;
                return Task.FromResult(head);
            }

            var get = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            get.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(get);
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(
            new Dictionary<string, string> { ["model.onnx"] = "https://example.test/model.onnx" },
            new Dictionary<string, string> { ["model.onnx"] = expectedLowerHex });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        Assert.True(result.IsSuccess);
        Assert.Equal(payload, await File.ReadAllBytesAsync(finalPath));
        Assert.False(File.Exists(finalPath + ".part"));
    }

    /* Verifies a mismatched SHA-256 digest deletes .part, leaves no final file, and returns failure */
    [Fact]
    public async Task DownloadModelAsync_WithMismatchedChecksum_DeletesPartAndReturnsFailure()
    {
        // Arrange
        byte[] payload = CreateBytes(512, 0x91);
        string wrongHash = new('0', 64);
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = payload.Length;
                return Task.FromResult(head);
            }

            var get = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            get.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(get);
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(
            new Dictionary<string, string> { ["model.onnx"] = "https://example.test/model.onnx" },
            new Dictionary<string, string> { ["model.onnx"] = wrongHash });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("Checksum verification failed", result.ErrorMessage);
        Assert.False(File.Exists(finalPath + ".part"));
        Assert.False(File.Exists(finalPath));
    }

    /* Verifies empty, whitespace, and path-traversal manifest filenames are rejected before any HTTP call */
    [Theory]
    [InlineData("../escape.onnx")]
    [InlineData("sub/../../escape.onnx")]
    [InlineData("/etc/passwd")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task DownloadModelAsync_WithInvalidManifestFileName_RejectsBeforeAnyHttpRequest(string fileName)
    {
        // Arrange
        int requestCount = 0;
        using var handler = new StubHttpMessageHandler((_, _) =>
        {
            requestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            [fileName] = "https://example.test/file.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("Invalid model file path", result.ErrorMessage);
        Assert.Equal(0, requestCount);
    }

    /* Verifies backslash path traversal manifest entries are rejected before any HTTP request */
    [Fact]
    public async Task DownloadModelAsync_WithBackslashPathTraversal_RejectsManifestPath()
    {
        // Arrange
        int requestCount = 0;
        using var handler = new StubHttpMessageHandler((_, _) =>
        {
            requestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["..\\escape.onnx"] = "https://example.test/file.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(0, requestCount);
    }

    /* Verifies cancellation stops the download with the expected message while preserving .part for future resume */
    [Fact]
    public async Task DownloadModelAsync_WhenCanceledMidDownload_ReturnsCanceledFailureAndPreservesPartFile()
    {
        // Arrange
        byte[] firstChunk = CreateBytes(128, 0xAB);
        using var cts = new CancellationTokenSource();
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = 1024;
                return Task.FromResult(head);
            }

            var content = new StreamContent(new CancelingReadStream(firstChunk, cts));
            content.Headers.ContentLength = 1024;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, cts.Token)
            .WaitAsync(TestTimeout);

        // Assert
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        string partPath = finalPath + ".part";
        Assert.True(result.IsFailure);
        Assert.Equal("Model download was canceled.", result.ErrorMessage);
        Assert.False(File.Exists(finalPath));
        Assert.True(File.Exists(partPath));
        Assert.Equal(firstChunk, await File.ReadAllBytesAsync(partPath));
    }

    /* Verifies cancellation during the HEAD probe propagates immediately without falling back to a GET probe */
    [Fact]
    public async Task DownloadModelAsync_WhenCanceledDuringHeadProbe_ReturnsCanceledWithoutGetProbe()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        int headCount = 0;
        int getCount = 0;
        using var handler = new StubHttpMessageHandler((req, token) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                headCount++;
                cts.Cancel();
                token.ThrowIfCancellationRequested();
            }

            getCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, cts.Token)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Model download was canceled.", result.ErrorMessage);
        Assert.Equal(1, headCount);
        Assert.Equal(0, getCount);
    }

    /* Verifies cancellation during the fallback GET probe stops immediately without starting the download GET */
    [Fact]
    public async Task DownloadModelAsync_WhenCanceledDuringGetProbe_ReturnsCanceledWithoutDownloadGet()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        int headCount = 0;
        int getCount = 0;
        using var handler = new StubHttpMessageHandler((req, token) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                headCount++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.MethodNotAllowed));
            }

            getCount++;
            cts.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, cts.Token)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Model download was canceled.", result.ErrorMessage);
        Assert.Equal(1, headCount);
        Assert.Equal(1, getCount);
    }

    /* Verifies truncated response streams shorter than Content-Length delete .part and return an incomplete-download failure */
    [Fact]
    public async Task DownloadModelAsync_WhenResponseStreamTruncatesBeforeContentLength_ReturnsFailure()
    {
        // Arrange
        const long advertisedLength = 1000;
        byte[] truncatedPayload = CreateBytes(100, 0xCD);
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = advertisedLength;
                return Task.FromResult(head);
            }

            var get = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new TruncatedHttpContent(advertisedLength, truncatedPayload)
            };
            return Task.FromResult(get);
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("Incomplete download", result.ErrorMessage);
        Assert.False(File.Exists(finalPath + ".part"));
        Assert.False(File.Exists(finalPath));
    }

    /* Verifies truncation is caught against HEAD expected length even when GET omits Content-Length */
    [Fact]
    public async Task DownloadModelAsync_WhenGetOmitsContentLengthAndTruncatesBelowHeadLength_DeletesPartAndFails()
    {
        // Arrange
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = 1000;
                return Task.FromResult(head);
            }

            var content = new StreamContent(new ChunkedReadStream([(CreateBytes(100, 0xCE), 0, null)]));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("Incomplete download", result.ErrorMessage);
        Assert.False(File.Exists(finalPath + ".part"));
        Assert.False(File.Exists(finalPath));
    }

    /* Verifies a resumed 206 without GET Content-Length fails and deletes .part when combined bytes are below HEAD length */
    [Fact]
    public async Task DownloadModelAsync_ResumedPartialWithoutGetContentLength_TruncatedFailsAndDeletesPart()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        string partPath = finalPath + ".part";
        await File.WriteAllBytesAsync(partPath, CreateBytes(400, 0xCF));

        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = 1000;
                return Task.FromResult(head);
            }

            var content = new StreamContent(new ChunkedReadStream([(CreateBytes(100, 0xD0), 0, null)]));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("Incomplete download", result.ErrorMessage);
        Assert.False(File.Exists(partPath));
        Assert.False(File.Exists(finalPath));
    }

    /* Verifies a resumed 206 without GET Content-Length succeeds when existing plus received bytes equal HEAD length */
    [Fact]
    public async Task DownloadModelAsync_ResumedPartialWithoutGetContentLength_MatchingHeadLengthSucceeds()
    {
        // Arrange
        Directory.CreateDirectory(_destinationFolder);
        byte[] fullPayload = CreateBytes(1000, 0xD1);
        string finalPath = Path.Combine(_destinationFolder, "model.onnx");
        string partPath = finalPath + ".part";
        await File.WriteAllBytesAsync(partPath, fullPayload[..400]);

        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = fullPayload.Length;
                return Task.FromResult(head);
            }

            var content = new StreamContent(new ChunkedReadStream([(fullPayload[400..], 0, null)]));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
        });
        using var httpClient = new HttpClient(handler);
        var downloader = new HttpModelDownloader(httpClient);
        ModelMetadata model = CreateModel(new Dictionary<string, string>
        {
            ["model.onnx"] = "https://example.test/model.onnx"
        });

        // Act
        Result result = await downloader
            .DownloadModelAsync(model, _destinationFolder, null, CancellationToken.None)
            .WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(fullPayload, await File.ReadAllBytesAsync(finalPath));
        Assert.False(File.Exists(partPath));
    }

    /* Builds a ModelMetadata test record with optional SHA-256 checksums */
    private static ModelMetadata CreateModel(
        Dictionary<string, string> files,
        IReadOnlyDictionary<string, string>? checksums = null) =>
        new(
            new ModelId("test-engine", "test-model"),
            "Test Model",
            files,
            IsDownloaded: false,
            FileChecksums: checksums);

    /* Generates deterministic pseudo-pattern bytes of the requested length */
    private static byte[] CreateBytes(int length, byte seed)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < length; i++)
            data[i] = (byte)((seed + i * 31) & 0xFF);
        return data;
    }

    /* Computes an uppercase hexadecimal SHA-256 digest of the given byte array */
    private static string ComputeSha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data));

    /* Cleans up the isolated temporary folder created for the test */
    public void Dispose() => _pathProvider.Dispose();

    /* Delegate-backed HttpMessageHandler stub for deterministic HTTP protocol tests */
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        /* Request dispatch delegate configured by each test */
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        /* Constructs the stub with the supplied request handler */
        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        /* Invokes the configured delegate for each outgoing HTTP request */
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _handler(request, cancellationToken);
    }

    /* Thread-safe synchronous IProgress<double> collector avoiding SynchronizationContext timing races */
    private sealed class RecordingProgress : IProgress<double>
    {
        /* Guards access to the recorded percentage list */
        private readonly Lock _lock = new();

        /* Stores reported progress values in emission order */
        private readonly List<double> _values = [];

        /* Returns a snapshot copy of all recorded progress values */
        public List<double> Values
        {
            get
            {
                lock (_lock)
                    return [.. _values];
            }
        }

        /* Appends one reported progress value */
        public void Report(double value)
        {
            lock (_lock)
                _values.Add(value);
        }
    }

    /* Stream that delivers one chunk of bytes and cancels the supplied CTS on the next read */
    private sealed class CancelingReadStream : Stream
    {
        /* Bytes delivered on the first ReadAsync call */
        private readonly byte[] _firstChunk;

        /* Token source canceled when the second read begins */
        private readonly CancellationTokenSource _cts;

        /* Tracks whether the initial chunk has already been returned */
        private bool _emittedFirstChunk;

        /* Stream supports reading only */
        public override bool CanRead => true;

        /* Stream does not support seeking */
        public override bool CanSeek => false;

        /* Stream does not support writing */
        public override bool CanWrite => false;

        /* Length is unsupported on this synthetic stream */
        public override long Length => throw new NotSupportedException();

        /* Position is unsupported on this synthetic stream */
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /* Initializes the stream with the first chunk and token source to cancel */
        public CancelingReadStream(byte[] firstChunk, CancellationTokenSource cts)
        {
            _firstChunk = firstChunk;
            _cts = cts;
        }

        /* Synchronous read is unused by HttpModelDownloader */
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        /* Emits the first chunk once, then cancels the CTS and throws OperationCanceledException */
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_emittedFirstChunk)
            {
                _emittedFirstChunk = true;
                _firstChunk.CopyTo(buffer.Span);
                return ValueTask.FromResult(_firstChunk.Length);
            }

            _cts.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(0);
        }

        /* Flush is a no-op for a read-only stream */
        public override void Flush()
        {
        }

        /* Seeking is unsupported */
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /* SetLength is unsupported */
        public override void SetLength(long value) => throw new NotSupportedException();

        /* Writing is unsupported */
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /* Stream delivering scripted chunks with optional pre-chunk delay or injected exception */
    private sealed class ChunkedReadStream : Stream
    {
        /* Ordered sequence of chunk payloads, delays in milliseconds, and optional faults */
        private readonly (byte[]? Data, int DelayMs, Exception? Fault)[] _steps;

        /* Uses a tight Stopwatch wait for sub-10ms delays to avoid timer-resolution overshoot past 50ms */
        private readonly bool _useSpinWaitForShortDelays;

        /* Current step index */
        private int _index;

        /* Stream supports reading only */
        public override bool CanRead => true;

        /* Stream does not support seeking */
        public override bool CanSeek => false;

        /* Stream does not support writing */
        public override bool CanWrite => false;

        /* Length is unsupported on this synthetic stream */
        public override long Length => throw new NotSupportedException();

        /* Position is unsupported on this synthetic stream */
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /* Initializes the stream with the ordered steps to replay on ReadAsync calls */
        public ChunkedReadStream(
            (byte[]? Data, int DelayMs, Exception? Fault)[] steps,
            bool useSpinWaitForShortDelays = false)
        {
            _steps = steps;
            _useSpinWaitForShortDelays = useSpinWaitForShortDelays;
        }

        /* Synchronous read is unused by HttpModelDownloader */
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        /* Returns the next scripted chunk after any requested delay, throws Fault if set, or returns 0 at EOF */
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_index >= _steps.Length)
                return 0;

            var (data, delayMs, fault) = _steps[_index++];
            if (delayMs > 0)
            {
                if (_useSpinWaitForShortDelays && delayMs < 10)
                {
                    long target = Stopwatch.GetTimestamp() + Stopwatch.Frequency * delayMs / 1000;
                    while (Stopwatch.GetTimestamp() < target)
                        Thread.SpinWait(16);
                }
                else
                {
                    await Task.Delay(delayMs, cancellationToken);
                }
            }

            if (fault != null)
                throw fault;

            if (data == null || data.Length == 0)
                return 0;

            data.CopyTo(buffer.Span);
            return data.Length;
        }

        /* Flush is a no-op for a read-only stream */
        public override void Flush()
        {
        }

        /* Seeking is unsupported */
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /* SetLength is unsupported */
        public override void SetLength(long value) => throw new NotSupportedException();

        /* Writing is unsupported */
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /* HttpContent that advertises a larger Content-Length header than the stream actually yields */
    private sealed class TruncatedHttpContent : HttpContent
    {
        /* Expected length exposed via Content-Length header */
        private readonly long _advertisedLength;

        /* Actual shorter byte payload returned when reading the stream */
        private readonly byte[] _actualBytes;

        /* Initializes content with distinct advertised and actual byte lengths */
        public TruncatedHttpContent(long advertisedLength, byte[] actualBytes)
        {
            _advertisedLength = advertisedLength;
            _actualBytes = actualBytes;
            Headers.ContentLength = advertisedLength;
        }

        /* Writes only the truncated payload to the target stream */
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(_actualBytes).AsTask();

        /* Reports the larger advertised length to HTTP header inspection */
        protected override bool TryComputeLength(out long length)
        {
            length = _advertisedLength;
            return true;
        }

        /* Returns a stream containing only the truncated byte payload */
        protected override Task<Stream> CreateContentReadStreamAsync() =>
            Task.FromResult<Stream>(new MemoryStream(_actualBytes, writable: false));
    }
}
