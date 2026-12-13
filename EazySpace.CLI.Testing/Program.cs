using System.Net;
using System.Text;
using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;

var options = TestOptions.Parse(args, S3Settings.Load());
Environment.ExitCode = await RunS3UploadDeleteTestAsync(options);

static async Task<int> RunS3UploadDeleteTestAsync(TestOptions options)
{
    var objectKey = $"l1/l2/s3-test-{Guid.NewGuid():N}.txt";
    var payload = Encoding.UTF8.GetBytes($"EazyStorage S3 upload/delete test {Guid.NewGuid():N}");
    using var s3 = CreateS3Client(options);

    try
    {
        Console.WriteLine($"Testing S3 at {options.BaseUrl}{options.Bucket}/ (key: {objectKey})");
        await UploadAsync(s3, options.Bucket, objectKey, payload);
        await VerifyMetadataAndListAsync(s3, options.Bucket, objectKey, payload.Length);
        await VerifyDownloadAsync(s3, options.Bucket, objectKey, payload);

        if (options.KeepResources)
        {
            Console.WriteLine($"PASS retained object {objectKey}");
            return 0;
        }

        await DeleteAndVerifyGoneAsync(s3, options.Bucket, objectKey);
        Console.WriteLine("ALL S3 UPLOAD/DELETE CHECKS PASSED.");
        return 0;
    }
    catch (AmazonS3Exception ex)
    {
        Console.Error.WriteLine($"FAIL S3 HTTP {(int)ex.StatusCode} {ex.StatusCode}; Code={ex.ErrorCode ?? "(none)"}; {ex.Message}");
        return 1;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"FAIL: {ex.Message}");
        return 1;
    }
}

static AmazonS3Client CreateS3Client(TestOptions options) =>
    new(options.ApiKey, options.ApiKey, new AmazonS3Config
    {
        ServiceURL = options.BaseUrl.TrimEnd('/'),
        ForcePathStyle = true,
        AuthenticationRegion = "us-east-1"
    });

static async Task UploadAsync(AmazonS3Client s3, string bucket, string key, byte[] payload)
{
    await using var stream = new MemoryStream(payload);
    await s3.PutObjectAsync(new PutObjectRequest
    {
        BucketName = bucket,
        Key = key,
        InputStream = stream,
        ContentType = "text/plain"
    });
    Console.WriteLine($"PASS uploaded {key} ({payload.Length} bytes)");
}

static async Task VerifyMetadataAndListAsync(AmazonS3Client s3, string bucket, string key, int expectedLength)
{
    var metadata = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = key });
    Check(metadata.ContentLength == expectedLength, "metadata ContentLength matches uploaded size");
    Console.WriteLine("PASS HEAD object metadata verified");

    var list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = key });
    Check(list.S3Objects.Any(x => x.Key == key), "ListObjectsV2 includes uploaded object");
    Console.WriteLine("PASS ListObjectsV2 verified");
}

static async Task VerifyDownloadAsync(AmazonS3Client s3, string bucket, string key, byte[] expected)
{
    using var response = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key });
    await using var buffer = new MemoryStream();
    await response.ResponseStream.CopyToAsync(buffer);
    Check(buffer.ToArray().AsSpan().SequenceEqual(expected), "downloaded bytes match uploaded payload");
    Console.WriteLine("PASS GET object content verified");
}

static async Task DeleteAndVerifyGoneAsync(AmazonS3Client s3, string bucket, string key)
{
    await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = key });
    Console.WriteLine($"PASS deleted {key}");

    try
    {
        await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = key });
        throw new InvalidOperationException("Deleted object is still accessible via HEAD.");
    }
    catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
    {
        Console.WriteLine("PASS verified deleted object returns 404 NotFound");
    }
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException($"Check failed: {message}.");
}

sealed record TestOptions(string BaseUrl, string Bucket, string ApiKey, bool KeepResources, bool AllowInsecureHttp)
{
    public static TestOptions Parse(string[] args, S3Settings settings)
    {
        var baseUrl = Environment.GetEnvironmentVariable("EAZYSTORAGE_BASE_URL") ?? settings.BaseUrl ?? "http://localhost:5000/";
        var bucket = Environment.GetEnvironmentVariable("EAZYSTORAGE_BUCKET") ?? settings.Bucket ?? "cli-test";
        var apiKey = Environment.GetEnvironmentVariable("EAZYSTORAGE_API_KEY") ?? settings.ApiKey ?? "P@ssw0rd@1";
        var keepResources = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--base-url" when i + 1 < args.Length: baseUrl = args[++i]; break;
                case "--bucket" when i + 1 < args.Length: bucket = args[++i]; break;
                case "--api-key" when i + 1 < args.Length: apiKey = args[++i]; break;
                case "--keep-resources": keepResources = true; break;
                case "--help" or "-h":
                    Console.WriteLine("Usage: dotnet run -- [--base-url URL] [--bucket NAME] [--api-key KEY] [--keep-resources]");
                    Environment.Exit(0);
                    break;
                default: throw new ArgumentException($"Unknown or incomplete option: {args[i]}");
            }
        }

        if (!baseUrl.EndsWith('/')) baseUrl += "/";
        return new TestOptions(baseUrl, bucket, apiKey, keepResources, settings.AllowInsecureHttp ?? false);
    }
}

sealed record S3Settings(string? BaseUrl, string? Bucket, string? ApiKey, bool? AllowInsecureHttp = null)
{
    public static S3Settings Load()
    {
        var baseSettings = LoadFromFile("appsettings.json");
        var localSettings = LoadFromFile("appsettings.local.json");
        return new S3Settings(
            localSettings.BaseUrl ?? baseSettings.BaseUrl,
            localSettings.Bucket ?? baseSettings.Bucket,
            localSettings.ApiKey ?? baseSettings.ApiKey,
            localSettings.AllowInsecureHttp ?? baseSettings.AllowInsecureHttp);
    }

    private static S3Settings LoadFromFile(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, fileName);
        if (!File.Exists(path)) return new S3Settings(null, null, null);
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (!document.RootElement.TryGetProperty("S3", out var section)) return new S3Settings(null, null, null);

        return new S3Settings(
            GetString(section, "BaseUrl"),
            GetString(section, "Bucket"),
            GetString(section, "APIKey") ?? GetString(section, "AccessKey"),
            section.TryGetProperty("AllowInsecureHttp", out var allow) ? allow.GetBoolean() : null);
    }

    private static string? GetString(JsonElement section, string name) =>
        section.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
}
