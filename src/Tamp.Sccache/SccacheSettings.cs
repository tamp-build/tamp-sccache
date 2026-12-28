namespace Tamp.Sccache;

/// <summary>
/// Common shape shared by every <c>sccache</c> verb. sccache is configured almost entirely
/// through environment variables (storage backends, cache size, etc.); the CLI args are mostly
/// daemon-control verbs. Settings classes expose typed builders that emit the right env vars
/// rather than CLI flags.
/// </summary>
public abstract class SccacheSettingsBase
{
    /// <summary>Working directory for the spawned sccache process.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Per-invocation environment variables (storage backend config + any extras).</summary>
    public Dictionary<string, string> EnvironmentVariables { get; } = new();

    /// <summary>Subclasses override to return their flag tokens (e.g. <c>["--start-server"]</c>).</summary>
    protected abstract IEnumerable<string> Flags { get; }

    /// <summary>Subclasses may collect additional positional/named args.</summary>
    protected virtual void AppendArguments(List<string> args) { }

    /// <summary>Subclasses may attach Secrets that are masked in the printed CommandPlan.</summary>
    protected virtual IReadOnlyList<Secret> CollectSecrets() => Array.Empty<Secret>();

    internal CommandPlan ToCommandPlan(Tool tool)
    {
        if (tool is null) throw new ArgumentNullException(nameof(tool));
        var args = new List<string>(Flags);
        AppendArguments(args);
        return new CommandPlan
        {
            Executable = tool.Executable.Value,
            Arguments = args,
            Environment = new Dictionary<string, string>(EnvironmentVariables),
            WorkingDirectory = WorkingDirectory ?? tool.WorkingDirectory,
            Secrets = CollectSecrets(),
        };
    }
}

/// <summary>
/// Storage-backend configuration. Backends are mutually exclusive — pick exactly one of:
/// <c>Local</c>, <c>S3</c>, <c>AzureBlob</c>, <c>Gcs</c>, <c>Redis</c>, <c>Memcached</c>,
/// or <c>GitHubActionsCache</c>. Validation runs at <see cref="ApplyTo"/> time.
/// </summary>
public sealed class SccacheStorageSettings
{
    // Local
    public string? LocalDir { get; set; }
    public string? LocalCacheSize { get; set; }

    // S3
    public string? S3Bucket { get; set; }
    public string? S3Region { get; set; }
    public string? S3KeyPrefix { get; set; }
    public string? S3Endpoint { get; set; }       // for S3-compatible (MinIO etc.)

    /// <summary>
    /// Addressing style. <c>false</c> asks for virtual-host style (<c>bucket.host</c>) through
    /// <c>SCCACHE_S3_ENABLE_VIRTUAL_HOST_STYLE</c>, which sccache reads from 0.11.0 on; <c>true</c> or null is
    /// path style (<c>host/bucket</c>), sccache's default.
    /// </summary>
    public bool? S3UsePathStyle { get; set; }

    /// <summary>
    /// Force the protocol of the endpoint (<c>SCCACHE_S3_USE_SSL</c>): <c>true</c> is HTTPS and <c>false</c> is HTTP,
    /// whatever scheme the endpoint has. Null leaves the endpoint's own scheme alone.
    /// </summary>
    public bool? S3UseSsl { get; set; }

    public bool? S3NoCredentials { get; set; }    // for public-read buckets

    // Azure Blob
    public Secret? AzureConnectionString { get; set; }
    public string? AzureBlobContainer { get; set; }
    public string? AzureBlobKeyPrefix { get; set; }

    // GCS
    public string? GcsBucket { get; set; }
    public string? GcsRwMode { get; set; }        // READ_ONLY | READ_WRITE
    public string? GcsKeyPath { get; set; }       // service account JSON path
    public string? GcsKeyPrefix { get; set; }

    // Redis

    /// <summary>
    /// Address of a single Redis node (<c>SCCACHE_REDIS_ENDPOINT</c>), for example <c>redis://host:6379</c>.
    /// A user name, password or <c>?db=</c> in it is passed to sccache in the separate variables; prefer
    /// <see cref="RedisPassword"/>, because this property is a plain string.
    /// </summary>
    public string? RedisUrl { get; set; }

    /// <summary>User name for a Redis with ACL users (<c>SCCACHE_REDIS_USERNAME</c>).</summary>
    public string? RedisUsername { get; set; }

    public Secret? RedisPassword { get; set; }
    public int? RedisDb { get; set; }
    public int? RedisTtlSeconds { get; set; }

    // Memcached
    public string? MemcachedEndpoint { get; set; }
    public int? MemcachedTtlSeconds { get; set; }

    // GitHub Actions cache
    public bool? GitHubActionsCacheEnabled { get; set; }
    public string? GitHubActionsCacheVersion { get; set; }

    // ── Per-worker parallel-safety (#18, ADR 0019 Pillar 4). Correct-by-default:
    // N agents in N worktrees get non-cross-contaminated caches without opting in.
    // Namespaces the local dir cache and shared-backend key prefixes by a stable
    // per-worker discriminator. Opt out (SetPerWorker(false)) for intentional sharing.

    /// <summary>When true (default), namespace the cache by a per-worker discriminator so parallel worktrees don't collide.</summary>
    public bool PerWorker { get; set; } = true;

    /// <summary>Explicit per-worker discriminator; null auto-resolves via <see cref="WorkerScope"/> (<c>TAMP_WORKER_ID</c> → worktree hash).</summary>
    public string? WorkerScopeId { get; set; }

    /// <summary>Enable/disable per-worker cache namespacing. Disable for a deliberately shared cache.</summary>
    public SccacheStorageSettings SetPerWorker(bool on = true) { PerWorker = on; return this; }

    /// <summary>Pin the per-worker discriminator explicitly (implies <see cref="PerWorker"/>).</summary>
    public SccacheStorageSettings SetWorkerScope(string discriminator)
    {
        WorkerScopeId = discriminator;
        PerWorker = true;
        return this;
    }

    public SccacheStorageSettings SetLocal(string dir, string? cacheSize = null) { LocalDir = dir; LocalCacheSize = cacheSize; return this; }
    public SccacheStorageSettings SetS3(string bucket, string region, string? keyPrefix = null) { S3Bucket = bucket; S3Region = region; S3KeyPrefix = keyPrefix; return this; }

    /// <summary>
    /// Use an S3-compatible server (MinIO, R2, ...) instead of AWS.
    /// </summary>
    /// <param name="endpoint">
    /// The server's URL. Write the scheme: sccache connects with the one given here. Without a scheme the
    /// connection is HTTPS with path style and HTTP with virtual-host style, unless <see cref="SetS3UseSsl"/> decides.
    /// </param>
    /// <param name="usePathStyle">
    /// <c>true</c> (default) addresses the bucket as <c>host/bucket</c>, <c>false</c> as <c>bucket.host</c>
    /// (sccache 0.11.0 or newer).
    /// </param>
    public SccacheStorageSettings SetS3Endpoint(string endpoint, bool usePathStyle = true) { S3Endpoint = endpoint; S3UsePathStyle = usePathStyle; return this; }

    /// <summary>Force HTTPS (<c>true</c>) or HTTP (<c>false</c>) for the S3 endpoint, overriding the scheme in its URL.</summary>
    public SccacheStorageSettings SetS3UseSsl(bool v = true) { S3UseSsl = v; return this; }

    public SccacheStorageSettings SetS3NoCredentials(bool v = true) { S3NoCredentials = v; return this; }
    public SccacheStorageSettings SetAzureBlob(string container, Secret connectionString, string? keyPrefix = null)
        { AzureBlobContainer = container; AzureConnectionString = connectionString; AzureBlobKeyPrefix = keyPrefix; return this; }
    public SccacheStorageSettings SetGcs(string bucket, string? keyPath = null, string? rwMode = null, string? keyPrefix = null)
        { GcsBucket = bucket; GcsKeyPath = keyPath; GcsRwMode = rwMode; GcsKeyPrefix = keyPrefix; return this; }

    /// <summary>Use a single Redis node.</summary>
    /// <param name="url">
    /// The node's address, for example <c>redis://host:6379</c> (<c>rediss://</c> for TLS). A user name, password or
    /// <c>?db=</c> in the URL still works, but not together with the same value given separately.
    /// </param>
    /// <param name="password">The password, masked in Tamp's output.</param>
    /// <param name="db">The database number; sccache's default is 0.</param>
    /// <param name="ttlSeconds">Lifetime of a cache entry.</param>
    public SccacheStorageSettings SetRedis(string url, Secret? password = null, int? db = null, int? ttlSeconds = null)
        { RedisUrl = url; RedisPassword = password; RedisDb = db; RedisTtlSeconds = ttlSeconds; return this; }

    /// <summary>User name for a Redis with ACL users. Call it next to <see cref="SetRedis"/>, which takes the password.</summary>
    public SccacheStorageSettings SetRedisUsername(string username) { RedisUsername = username; return this; }

    public SccacheStorageSettings SetMemcached(string endpoint, int? ttlSeconds = null) { MemcachedEndpoint = endpoint; MemcachedTtlSeconds = ttlSeconds; return this; }
    public SccacheStorageSettings SetGitHubActionsCache(string? version = null) { GitHubActionsCacheEnabled = true; GitHubActionsCacheVersion = version; return this; }

    /// <summary>Count of backends that have any field set. Used to enforce mutual exclusion.</summary>
    internal int BackendCount =>
        (LocalDir is not null ? 1 : 0) +
        (S3Bucket is not null ? 1 : 0) +
        (AzureBlobContainer is not null ? 1 : 0) +
        (GcsBucket is not null ? 1 : 0) +
        (RedisUrl is not null ? 1 : 0) +
        (MemcachedEndpoint is not null ? 1 : 0) +
        (GitHubActionsCacheEnabled == true ? 1 : 0);

    /// <summary>Apply backend env vars to a target dictionary. Validates exactly-one-backend.</summary>
    internal void ApplyTo(Dictionary<string, string> env)
    {
        if (BackendCount > 1)
            throw new InvalidOperationException(
                "sccache backends are mutually exclusive — pick exactly one of Local / S3 / AzureBlob / Gcs / Redis / Memcached / GitHubActionsCache.");

        // #18: resolve the per-worker discriminator once (null when disabled). It only namespaces
        // the ACTIVE backend — never fabricates a prefix for a backend that isn't configured.
        var scope = PerWorker ? (WorkerScopeId ?? WorkerScope.Discriminator()) : null;
        if (string.IsNullOrWhiteSpace(scope)) scope = null;

        if (LocalDir is not null) env["SCCACHE_DIR"] = scope is null ? LocalDir : PathJoin(LocalDir, scope);
        if (LocalCacheSize is not null) env["SCCACHE_CACHE_SIZE"] = LocalCacheSize;

        var s3Scope = S3Bucket is not null ? scope : null;
        if (S3Bucket is not null) env["SCCACHE_BUCKET"] = S3Bucket;
        if (S3Region is not null) env["SCCACHE_REGION"] = S3Region;
        if (S3KeyPrefix is not null || s3Scope is not null) env["SCCACHE_S3_KEY_PREFIX"] = KeyPrefix(S3KeyPrefix, s3Scope);
        if (S3Endpoint is not null) env["SCCACHE_ENDPOINT"] = S3Endpoint;
        // #22: addressing style and TLS are two separate switches in sccache.
        if (S3UsePathStyle is false) env["SCCACHE_S3_ENABLE_VIRTUAL_HOST_STYLE"] = "true";
        if (ResolveS3UseSsl() is bool ssl) env["SCCACHE_S3_USE_SSL"] = ssl ? "true" : "false";
        if (S3NoCredentials is true) env["SCCACHE_S3_NO_CREDENTIALS"] = "true";

        var azureScope = AzureBlobContainer is not null ? scope : null;
        if (AzureBlobContainer is not null) env["SCCACHE_AZURE_BLOB_CONTAINER"] = AzureBlobContainer;
        if (AzureConnectionString is not null) env["SCCACHE_AZURE_CONNECTION_STRING"] = AzureConnectionString.Reveal();
        if (AzureBlobKeyPrefix is not null || azureScope is not null)
            env["SCCACHE_AZURE_KEY_PREFIX"] = KeyPrefix(AzureBlobKeyPrefix, azureScope);

        var gcsScope = GcsBucket is not null ? scope : null;
        if (GcsBucket is not null) env["SCCACHE_GCS_BUCKET"] = GcsBucket;
        if (GcsKeyPath is not null) env["SCCACHE_GCS_KEY_PATH"] = GcsKeyPath;
        if (GcsRwMode is not null) env["SCCACHE_GCS_RW_MODE"] = GcsRwMode;
        if (GcsKeyPrefix is not null || gcsScope is not null)
            env["SCCACHE_GCS_KEY_PREFIX"] = KeyPrefix(GcsKeyPrefix, gcsScope);

        // #21: SCCACHE_REDIS (the old full-URL variable) refuses to be combined with a user name, password or db;
        // SCCACHE_REDIS_ENDPOINT takes them.
        var redis = ResolveRedis();
        if (redis.Endpoint is not null) env["SCCACHE_REDIS_ENDPOINT"] = redis.Endpoint;
        if (redis.Username is not null) env["SCCACHE_REDIS_USERNAME"] = redis.Username;
        if (redis.Password is not null) env["SCCACHE_REDIS_PASSWORD"] = redis.Password.Reveal();
        if (redis.Db is not null) env["SCCACHE_REDIS_DB"] = redis.Db;
        if (RedisTtlSeconds is int rt) env["SCCACHE_REDIS_EXPIRATION"] = rt.ToString();

        if (MemcachedEndpoint is not null) env["SCCACHE_MEMCACHED"] = MemcachedEndpoint;
        if (MemcachedTtlSeconds is int mt) env["SCCACHE_MEMCACHED_EXPIRATION"] = mt.ToString();

        if (GitHubActionsCacheEnabled is true) env["SCCACHE_GHA_ENABLED"] = "true";
        // GHA cache has no key-prefix env; SCCACHE_GHA_VERSION namespaces entries, so fold the
        // discriminator into the version for per-worker isolation.
        var ghaVersion = scope is not null && GitHubActionsCacheEnabled is true
            ? (GitHubActionsCacheVersion is null ? scope : $"{GitHubActionsCacheVersion}-{scope}")
            : GitHubActionsCacheVersion;
        if (ghaVersion is not null) env["SCCACHE_GHA_VERSION"] = ghaVersion;
    }

    /// <summary>
    /// The protocol override to emit, or null for none. sccache uses HTTP for an endpoint without a scheme, where
    /// this package has always meant HTTPS for a path-style endpoint; that case keeps its encryption.
    /// </summary>
    private bool? ResolveS3UseSsl()
    {
        if (S3UseSsl is not null) return S3UseSsl;
        var hasScheme = S3Endpoint?.Contains("://", StringComparison.Ordinal) ?? true;
        return S3UsePathStyle is true && !hasScheme ? true : null;
    }

    /// <summary>
    /// Split credentials and <c>?db=</c> out of <see cref="RedisUrl"/>. sccache honours them inside SCCACHE_REDIS but
    /// silently ignores them inside SCCACHE_REDIS_ENDPOINT, so they have to travel in variables of their own.
    /// </summary>
    private (string? Endpoint, string? Username, Secret? Password, string? Db) ResolveRedis()
    {
        var endpoint = RedisUrl;
        var username = RedisUsername;
        var password = RedisPassword;
        var db = RedisDb?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (endpoint is null) return (null, username, password, db);

        var query = endpoint.IndexOf('?', StringComparison.Ordinal);
        var urlDb = query < 0 ? null : endpoint[(query + 1)..].Split('&')
            .Where(p => p.StartsWith("db=", StringComparison.Ordinal))
            .Select(p => p["db=".Length..])
            .LastOrDefault();
        if (!string.IsNullOrEmpty(urlDb))
        {
            db = db is null ? urlDb : throw RedisConflict("database number");
            endpoint = endpoint[..query];   // db is the only parameter sccache reads
        }

        var scheme = endpoint.IndexOf("://", StringComparison.Ordinal);
        var start = scheme < 0 ? 0 : scheme + "://".Length;
        var end = endpoint.IndexOfAny(['/', '?', '#'], start);
        var at = endpoint[start..(end < 0 ? endpoint.Length : end)].LastIndexOf('@');
        if (at < 0) return (endpoint, username, password, db);

        var userInfo = endpoint.Substring(start, at).Split(':', 2);
        endpoint = endpoint.Remove(start, at + 1);
        if (userInfo[0].Length > 0)
            username = username is null ? Uri.UnescapeDataString(userInfo[0]) : throw RedisConflict("user name");
        if (userInfo.Length > 1 && userInfo[1].Length > 0)
            password = password is null
                ? new Secret("Redis password", Uri.UnescapeDataString(userInfo[1]))
                : throw RedisConflict("password");
        return (endpoint, username, password, db);
    }

    // Never put the URL in this message: it may hold a password.
    private static InvalidOperationException RedisConflict(string what) =>
        new($"The Redis {what} is given twice: in the URL and as a separate setting. Remove it from the URL.");

    /// <summary>Append a per-worker segment to a local cache directory (OS-native separator).</summary>
    private static string PathJoin(string dir, string segment) => System.IO.Path.Combine(dir, segment);

    /// <summary>
    /// Compose a cache key prefix from an optional base and an optional per-worker scope. With no
    /// scope the base is returned verbatim (backward-compatible, keeps any trailing slash); with a
    /// scope the two are '/'-joined.
    /// </summary>
    private static string KeyPrefix(string? basePrefix, string? scope)
    {
        if (string.IsNullOrWhiteSpace(scope)) return basePrefix ?? string.Empty;
        var b = basePrefix?.Trim().Trim('/');
        var parts = new[] { b, scope }.Where(p => !string.IsNullOrWhiteSpace(p));
        return string.Join("/", parts);
    }

    internal IReadOnlyList<Secret> CollectSecrets()
    {
        var list = new List<Secret>();
        if (AzureConnectionString is not null) list.Add(AzureConnectionString);
        if (ResolveRedis().Password is { } redisPassword) list.Add(redisPassword);
        return list;
    }
}

/// <summary>Settings for <c>sccache --start-server</c> — start the background daemon.</summary>
public sealed class SccacheStartSettings : SccacheSettingsBase
{
    public SccacheStorageSettings Storage { get; } = new();

    /// <summary>Compiler-error log level (<c>SCCACHE_LOG</c>): <c>error</c>, <c>warn</c>, <c>info</c>, <c>debug</c>, <c>trace</c>.</summary>
    public string? LogLevel { get; set; }

    /// <summary>Override the sccache listen address (<c>SCCACHE_SERVER_PORT</c>).</summary>
    public int? ServerPort { get; set; }

    /// <summary>Idle timeout before the daemon shuts itself down (<c>SCCACHE_IDLE_TIMEOUT</c>), seconds. <c>0</c> = never.</summary>
    public int? IdleTimeoutSeconds { get; set; }

    public SccacheStartSettings WithStorage(Action<SccacheStorageSettings> configure) { configure(Storage); return this; }
    public SccacheStartSettings SetLogLevel(string level) { LogLevel = level; return this; }
    public SccacheStartSettings SetServerPort(int port) { ServerPort = port; return this; }
    public SccacheStartSettings SetIdleTimeoutSeconds(int seconds) { IdleTimeoutSeconds = seconds; return this; }
    public SccacheStartSettings SetWorkingDirectory(string? cwd) { WorkingDirectory = cwd; return this; }
    public SccacheStartSettings SetEnvironmentVariable(string name, string value) { EnvironmentVariables[name] = value; return this; }

    protected override IEnumerable<string> Flags => new[] { "--start-server" };

    protected override IReadOnlyList<Secret> CollectSecrets() => Storage.CollectSecrets();

    protected override void AppendArguments(List<string> args)
    {
        // sccache --start-server takes no positional args; all config flows through env.
        Storage.ApplyTo(EnvironmentVariables);
        if (LogLevel is not null) EnvironmentVariables["SCCACHE_LOG"] = LogLevel;
        if (ServerPort is int port) EnvironmentVariables["SCCACHE_SERVER_PORT"] = port.ToString();
        if (IdleTimeoutSeconds is int idle)
        {
            if (idle < 0) throw new InvalidOperationException($"IdleTimeoutSeconds must be >= 0; got {idle}.");
            EnvironmentVariables["SCCACHE_IDLE_TIMEOUT"] = idle.ToString();
        }
    }
}

/// <summary>Settings for <c>sccache --stop-server</c>.</summary>
public sealed class SccacheStopSettings : SccacheSettingsBase
{
    public SccacheStopSettings SetWorkingDirectory(string? cwd) { WorkingDirectory = cwd; return this; }
    protected override IEnumerable<string> Flags => new[] { "--stop-server" };
}

/// <summary>Settings for <c>sccache --show-stats</c> / <c>--show-adv-stats</c>.</summary>
public sealed class SccacheStatsSettings : SccacheSettingsBase
{
    /// <summary>Use the advanced (per-cacheable-operation breakdown) stats variant.</summary>
    public bool Advanced { get; set; }

    /// <summary>Emit JSON instead of human-readable (<c>--stats-format json</c>).</summary>
    public bool Json { get; set; }

    public SccacheStatsSettings SetAdvanced(bool v = true) { Advanced = v; return this; }
    public SccacheStatsSettings SetJson(bool v = true) { Json = v; return this; }
    public SccacheStatsSettings SetWorkingDirectory(string? cwd) { WorkingDirectory = cwd; return this; }

    protected override IEnumerable<string> Flags
        => Advanced ? new[] { "--show-adv-stats" } : new[] { "--show-stats" };

    protected override void AppendArguments(List<string> args)
    {
        if (Json) { args.Add("--stats-format"); args.Add("json"); }
    }
}

/// <summary>Settings for <c>sccache --zero-stats</c>.</summary>
public sealed class SccacheZeroStatsSettings : SccacheSettingsBase
{
    public SccacheZeroStatsSettings SetWorkingDirectory(string? cwd) { WorkingDirectory = cwd; return this; }
    protected override IEnumerable<string> Flags => new[] { "--zero-stats" };
}

/// <summary>Settings for <c>sccache --version</c>.</summary>
public sealed class SccacheVersionSettings : SccacheSettingsBase
{
    public SccacheVersionSettings SetWorkingDirectory(string? cwd) { WorkingDirectory = cwd; return this; }
    protected override IEnumerable<string> Flags => new[] { "--version" };
}
