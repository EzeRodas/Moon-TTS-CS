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
            - _pathProvider
            - _destinationFolder
            - HttpModelDownloaderTests()
            - DownloadModelAsync_FreshSingleFile_DownloadsAtomicallyAndReports100()
            - DownloadModelAsync_FreshMultiFile_DownloadsAllFilesAtomicallyAndReports100()
            - DownloadModelAsync_WhenHeadFails_FallsBackToGetProbeAndDownloadsCleanly()
            - DownloadModelAsync_WhenFileAlreadyComplete_SkipsDownloadGetAndReports100()
            - DownloadModelAsync_WithExistingPartialFile_ResumesWithRangeAndAppendsBytes()
            - DownloadModelAsync_WhenRangeReturns416_DeletesStalePartAndRestartsFromByte0()
            - DownloadModelAsync_When416OccursAfterTwoTransientErrors_StillResetsAndRetriesFromZero()
            - DownloadModelAsync_WhenServerReturnsTransientStatus_RetriesAndSucceeds(HttpStatusCode statusCode)
            - DownloadModelAsync_WhenServerReturnsNotFound_CleansUpPartAndReturnsFailure()
            - DownloadModelAsync_WithValidChecksum_SucceedsAndMovesFinalFile()
            - DownloadModelAsync_WithMismatchedChecksum_DeletesPartAndReturnsFailure()
            - DownloadModelAsync_WithInvalidManifestFileName_RejectsBeforeAnyHttpRequest(string fileName)
            - DownloadModelAsync_WithBackslashPathTraversal_RejectsManifestPath()
            - DownloadModelAsync_WhenCanceledMidDownload_ReturnsCanceledFailureAndPreservesPartFile()
            - DownloadModelAsync_WhenResponseStreamTruncatesBeforeContentLength_ReturnsFailure()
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

    /* Verifies transient 503 and 429 responses retry once and succeed */
    [Theory]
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

    /* Verifies truncated response streams shorter than Content-Length fail and avoid committing the file */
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
        Assert.False(File.Exists(finalPath));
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
