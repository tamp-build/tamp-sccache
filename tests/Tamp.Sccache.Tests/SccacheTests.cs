using System;
using System.Collections.Generic;
using System.Linq;
using Tamp;
using Tamp.Sccache;
using Xunit;

namespace Tamp.Sccache.Tests;

public sealed class SccacheTests
{
    private static Tool FakeTool() => new(AbsolutePath.Create("/fake/sccache"));

    // ─── Start: backend configurations ───────────────────────────────────

    [Fact]
    public void Start_Local_Backend_Sets_Env_Vars()
    {
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetLocal("/tmp/sccache", "10G").SetPerWorker(false)));
        Assert.Equal("--start-server", plan.Arguments[0]);
        Assert.Equal("/tmp/sccache", plan.Environment["SCCACHE_DIR"]);
        Assert.Equal("10G", plan.Environment["SCCACHE_CACHE_SIZE"]);
    }

    [Fact]
    public void Start_S3_Backend_Sets_Bucket_Region_Prefix()
    {
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetS3("my-bucket", "us-east-1", "rust/").SetPerWorker(false)));
        Assert.Equal("my-bucket", plan.Environment["SCCACHE_BUCKET"]);
        Assert.Equal("us-east-1", plan.Environment["SCCACHE_REGION"]);
        Assert.Equal("rust/", plan.Environment["SCCACHE_S3_KEY_PREFIX"]);
    }

    [Fact]
    public void Start_S3_Compatible_Endpoint()
    {
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetS3("bucket", "us-east-1")
            .SetS3Endpoint("https://minio.example.com")));
        Assert.Equal("https://minio.example.com", plan.Environment["SCCACHE_ENDPOINT"]);
    }

    private static string EnvOf(Action<SccacheStorageSettings> storage)
    {
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => { b.SetPerWorker(false); storage(b); }));
        return string.Join("\n", plan.Environment.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Key}={e.Value}"));
    }

    // #22: the addressing style never decides the protocol. The whole S3 environment is asserted.
    [Theory]
    [InlineData("http://minio:9000", true, "")]
    [InlineData("https://minio:9000", true, "")]
    [InlineData("https://acct.r2.cloudflarestorage.com", false, "\nSCCACHE_S3_ENABLE_VIRTUAL_HOST_STYLE=true")]
    [InlineData("http://minio:9000", false, "\nSCCACHE_S3_ENABLE_VIRTUAL_HOST_STYLE=true")]
    // Without a scheme sccache would fall back to HTTP; the path-style default has always been HTTPS and stays so.
    [InlineData("minio:9000", true, "\nSCCACHE_S3_USE_SSL=true")]
    [InlineData("minio:9000", false, "\nSCCACHE_S3_ENABLE_VIRTUAL_HOST_STYLE=true")]
    public void Start_S3_Endpoint_Keeps_Its_Scheme(string endpoint, bool usePathStyle, string extra)
    {
        Assert.Equal(
            $"SCCACHE_BUCKET=cache\nSCCACHE_ENDPOINT={endpoint}\nSCCACHE_REGION=auto{extra}",
            EnvOf(b => b.SetS3("cache", "auto").SetS3Endpoint(endpoint, usePathStyle)));
    }

    [Theory]
    [InlineData("http://minio:9000", true, "true")]
    [InlineData("minio:9000", false, "false")]
    public void Start_S3_UseSsl_Is_Its_Own_Switch(string endpoint, bool useSsl, string expected)
    {
        Assert.Equal(
            $"SCCACHE_BUCKET=cache\nSCCACHE_ENDPOINT={endpoint}\nSCCACHE_REGION=auto\nSCCACHE_S3_USE_SSL={expected}",
            EnvOf(b => b.SetS3("cache", "auto").SetS3Endpoint(endpoint).SetS3UseSsl(useSsl)));
    }

    [Fact]
    public void Start_S3_No_Credentials_Public_Bucket()
    {
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetS3("public-bucket", "us-east-1").SetS3NoCredentials()));
        Assert.Equal("true", plan.Environment["SCCACHE_S3_NO_CREDENTIALS"]);
    }

    [Fact]
    public void Start_AzureBlob_Backend_Reveals_Connection_String()
    {
        var conn = new Secret("azure_conn", "DefaultEndpointsProtocol=https;AccountName=test;AccountKey=fake==");
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetAzureBlob("sccache", conn, "ci-runners/").SetPerWorker(false)));
        Assert.Equal("sccache", plan.Environment["SCCACHE_AZURE_BLOB_CONTAINER"]);
        Assert.Equal(
            "DefaultEndpointsProtocol=https;AccountName=test;AccountKey=fake==",
            plan.Environment["SCCACHE_AZURE_CONNECTION_STRING"]);
        Assert.Equal("ci-runners/", plan.Environment["SCCACHE_AZURE_KEY_PREFIX"]);
        Assert.Contains(conn, plan.Secrets);  // Secret flows for masking
    }

    [Fact]
    public void Start_Gcs_Backend()
    {
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetGcs("my-bucket", "/path/to/sa.json", "READ_WRITE", "rust/").SetPerWorker(false)));
        Assert.Equal("my-bucket", plan.Environment["SCCACHE_GCS_BUCKET"]);
        Assert.Equal("/path/to/sa.json", plan.Environment["SCCACHE_GCS_KEY_PATH"]);
        Assert.Equal("READ_WRITE", plan.Environment["SCCACHE_GCS_RW_MODE"]);
        Assert.Equal("rust/", plan.Environment["SCCACHE_GCS_KEY_PREFIX"]);
    }

    [Fact]
    public void Start_Redis_Backend_With_Password()
    {
        var pwd = new Secret("redis_pwd", "redispwd");
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetRedis("redis://redis.example.com:6379", pwd, db: 2, ttlSeconds: 86400)));
        Assert.Equal("redis://redis.example.com:6379", plan.Environment["SCCACHE_REDIS_ENDPOINT"]);
        Assert.False(plan.Environment.ContainsKey("SCCACHE_REDIS"));   // #21: refused next to a password or db
        Assert.Equal("redispwd", plan.Environment["SCCACHE_REDIS_PASSWORD"]);
        Assert.Equal("2", plan.Environment["SCCACHE_REDIS_DB"]);
        Assert.Equal("86400", plan.Environment["SCCACHE_REDIS_EXPIRATION"]);
        Assert.Contains(pwd, plan.Secrets);
        Assert.Equal(new[] { "--start-server" }, plan.Arguments);
    }

    [Fact]
    public void Start_Redis_Backend_With_Username()
    {
        Assert.Equal(
            "SCCACHE_REDIS_ENDPOINT=rediss://redis:6380\nSCCACHE_REDIS_PASSWORD=made-up\nSCCACHE_REDIS_USERNAME=ci",
            EnvOf(b => b.SetRedis("rediss://redis:6380", new Secret("redis_pwd", "made-up")).SetRedisUsername("ci")));
    }

    // sccache ignores credentials and ?db= inside SCCACHE_REDIS_ENDPOINT, so they must leave the URL.
    [Theory]
    [InlineData("redis://redis:6379", "SCCACHE_REDIS_ENDPOINT=redis://redis:6379")]
    [InlineData("redis:6379", "SCCACHE_REDIS_ENDPOINT=redis:6379")]
    [InlineData("redis://redis:6379/?db=12", "SCCACHE_REDIS_DB=12\nSCCACHE_REDIS_ENDPOINT=redis://redis:6379/")]
    [InlineData("redis://redis?db=1", "SCCACHE_REDIS_DB=1\nSCCACHE_REDIS_ENDPOINT=redis://redis")]
    [InlineData("redis://:p%40ss@redis:6379", "SCCACHE_REDIS_ENDPOINT=redis://redis:6379\nSCCACHE_REDIS_PASSWORD=p@ss")]
    [InlineData("rediss://ci:pw@redis:6380/?db=3",
        "SCCACHE_REDIS_DB=3\nSCCACHE_REDIS_ENDPOINT=rediss://redis:6380/\nSCCACHE_REDIS_PASSWORD=pw\nSCCACHE_REDIS_USERNAME=ci")]
    [InlineData("redis+unix:///run/redis.sock?db=2", "SCCACHE_REDIS_DB=2\nSCCACHE_REDIS_ENDPOINT=redis+unix:///run/redis.sock")]
    public void Start_Redis_Url_Parts_Move_To_Their_Own_Variables(string url, string expected)
        => Assert.Equal(expected, EnvOf(b => b.SetRedis(url)));

    [Fact]
    public void Start_Redis_Password_In_Url_Becomes_A_Secret()
    {
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => b.SetRedis("redis://:p%40ss@redis:6379")));
        Assert.Equal("p@ss", Assert.Single(plan.Secrets).Reveal());
    }

    [Theory]
    [InlineData("redis://:url-pw@redis")]
    [InlineData("redis://ci@redis")]
    [InlineData("redis://redis/?db=2")]
    public void Start_Redis_Value_In_Url_And_Setting_Is_Rejected(string url)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetRedis(url, new Secret("redis_pwd", "other-pw"), db: 1).SetRedisUsername("other"))));
        Assert.Contains("given twice", ex.Message);
        Assert.DoesNotContain("-pw", ex.Message);
    }

    [Fact]
    public void Start_Memcached_Backend()
    {
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetMemcached("memcached.example.com:11211", ttlSeconds: 3600)));
        Assert.Equal("memcached.example.com:11211", plan.Environment["SCCACHE_MEMCACHED"]);
        Assert.Equal("3600", plan.Environment["SCCACHE_MEMCACHED_EXPIRATION"]);
    }

    [Fact]
    public void Start_GitHub_Actions_Cache_Backend()
    {
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetGitHubActionsCache("v2").SetPerWorker(false)));
        Assert.Equal("true", plan.Environment["SCCACHE_GHA_ENABLED"]);
        Assert.Equal("v2", plan.Environment["SCCACHE_GHA_VERSION"]);
    }

    [Fact]
    public void Start_Multiple_Backends_Throws_Mutually_Exclusive()
    {
        Assert.Throws<InvalidOperationException>(() =>
            Sccache.Start(FakeTool(), s => s.WithStorage(b => b
                .SetLocal("/tmp/sccache")
                .SetS3("bucket", "us-east-1")))
            .Arguments.ToList());

        Assert.Throws<InvalidOperationException>(() =>
            Sccache.Start(FakeTool(), s => s.WithStorage(b => b
                .SetGitHubActionsCache()
                .SetMemcached("memcached:11211")))
            .Arguments.ToList());

        Assert.Throws<InvalidOperationException>(() =>
            Sccache.Start(FakeTool(), s => s.WithStorage(b => b
                .SetRedis("redis://x")
                .SetGcs("bucket")))
            .Arguments.ToList());
    }

    [Fact]
    public void Start_Without_Storage_Falls_Back_To_Default()
    {
        // sccache itself falls back to ~/.cache/sccache or %LOCALAPPDATA% — Tamp doesn't force a backend.
        var plan = Sccache.Start(FakeTool(), s => { });
        Assert.Single(plan.Arguments);
        Assert.Equal("--start-server", plan.Arguments[0]);
        Assert.Empty(plan.Environment);
    }

    [Fact]
    public void Start_Log_Level_And_Server_Port_And_Idle_Timeout()
    {
        var plan = Sccache.Start(FakeTool(), s => s
            .SetLogLevel("debug")
            .SetServerPort(4226)
            .SetIdleTimeoutSeconds(0));  // 0 = never timeout
        Assert.Equal("debug", plan.Environment["SCCACHE_LOG"]);
        Assert.Equal("4226", plan.Environment["SCCACHE_SERVER_PORT"]);
        Assert.Equal("0", plan.Environment["SCCACHE_IDLE_TIMEOUT"]);
    }

    [Fact]
    public void Start_Negative_Idle_Timeout_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            Sccache.Start(FakeTool(), s => s.SetIdleTimeoutSeconds(-1)).Arguments.ToList());
    }

    // ─── Stop / Stats / ZeroStats / Version ──────────────────────────────

    [Fact]
    public void Stop_Has_Verb()
    {
        var plan = Sccache.Stop(FakeTool());
        Assert.Equal(new[] { "--stop-server" }, plan.Arguments);
    }

    [Fact]
    public void Stats_Default_Is_Standard_Variant()
    {
        var plan = Sccache.Stats(FakeTool());
        Assert.Equal(new[] { "--show-stats" }, plan.Arguments);
    }

    [Fact]
    public void Stats_Advanced_Variant()
    {
        var plan = Sccache.Stats(FakeTool(), s => s.SetAdvanced());
        Assert.Equal(new[] { "--show-adv-stats" }, plan.Arguments);
    }

    [Fact]
    public void Stats_Json_Format()
    {
        var plan = Sccache.Stats(FakeTool(), s => s.SetJson());
        Assert.Equal(new[] { "--show-stats", "--stats-format", "json" }, plan.Arguments);
    }

    [Fact]
    public void Stats_Advanced_Json_Combined()
    {
        var plan = Sccache.Stats(FakeTool(), s => s.SetAdvanced().SetJson());
        Assert.Equal(new[] { "--show-adv-stats", "--stats-format", "json" }, plan.Arguments);
    }

    [Fact]
    public void ZeroStats_Has_Verb()
    {
        var plan = Sccache.ZeroStats(FakeTool());
        Assert.Equal(new[] { "--zero-stats" }, plan.Arguments);
    }

    [Fact]
    public void Version_Has_Verb()
    {
        var plan = Sccache.Version(FakeTool());
        Assert.Equal(new[] { "--version" }, plan.Arguments);
    }

    // ─── RustcWrapperEnv helper (the Tamp.Cargo integration point) ───────

    [Fact]
    public void RustcWrapperEnv_Default_Returns_Bare_Name()
    {
        var env = Sccache.RustcWrapperEnv();
        Assert.Equal("sccache", env["RUSTC_WRAPPER"]);
        Assert.Single(env);  // Only RUSTC_WRAPPER, nothing else
    }

    [Fact]
    public void RustcWrapperEnv_With_Absolute_Path()
    {
        var env = Sccache.RustcWrapperEnv("/usr/local/bin/sccache");
        Assert.Equal("/usr/local/bin/sccache", env["RUSTC_WRAPPER"]);
    }

    // ─── Raw escape hatch ─────────────────────────────────────────────────

    [Fact]
    public void Raw_Allows_Arbitrary_Args()
    {
        var plan = Sccache.Raw(FakeTool(), "rustc", "--crate-name", "foo");
        Assert.Equal(new[] { "rustc", "--crate-name", "foo" }, plan.Arguments);
    }

    [Fact]
    public void Raw_Rejects_Empty()
    {
        Assert.Throws<ArgumentException>(() => Sccache.Raw(FakeTool()));
    }

    // ─── WorkingDirectory + environment propagation ───────────────────────

    [Fact]
    public void WorkingDirectory_Propagates()
    {
        var plan = Sccache.Stats(FakeTool(), s => s.SetWorkingDirectory("/repo"));
        Assert.Equal("/repo", plan.WorkingDirectory);
    }

    [Fact]
    public void Extra_Env_Vars_Pass_Through()
    {
        var plan = Sccache.Start(FakeTool(), s => s
            .SetEnvironmentVariable("AWS_ACCESS_KEY_ID", "AKIA…")
            .WithStorage(b => b.SetS3("b", "r")));
        Assert.Equal("AKIA…", plan.Environment["AWS_ACCESS_KEY_ID"]);
    }

    // ─── #18 per-worker parallel-safety (correct-by-default) ──────────────

    [Fact]
    public void Local_Cache_Is_Namespaced_Per_Worker_By_Default()
    {
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetLocal("/tmp/sccache").SetWorkerScope("agent-3")));
        // The configured dir gets a per-worker segment appended.
        var dir = plan.Environment["SCCACHE_DIR"].Replace('\\', '/');
        Assert.StartsWith("/tmp/sccache/", dir);
        Assert.EndsWith("agent-3", dir);
        Assert.NotEqual("/tmp/sccache", dir);
    }

    [Fact]
    public void Different_Worker_Scopes_Get_Different_Local_Dirs()
    {
        string Dir(string worker) => Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetLocal("/tmp/sccache").SetWorkerScope(worker))).Environment["SCCACHE_DIR"];
        Assert.NotEqual(Dir("agent-1"), Dir("agent-2"));
    }

    [Fact]
    public void Shared_Backend_Prefix_Is_Namespaced_And_Preserves_Base_Prefix()
    {
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetS3("bucket", "us-east-1", "rust/").SetWorkerScope("agent-3")));
        var prefix = plan.Environment["SCCACHE_S3_KEY_PREFIX"];
        Assert.Equal("rust/agent-3", prefix);   // base prefix preserved, per-worker segment appended
    }

    [Fact]
    public void PerWorker_Off_Restores_Raw_Cache_Location_For_Intentional_Sharing()
    {
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetLocal("/tmp/sccache").SetPerWorker(false)));
        Assert.Equal("/tmp/sccache", plan.Environment["SCCACHE_DIR"]);
    }

    [Fact]
    public void PerWorker_Does_Not_Fabricate_A_Prefix_For_Inactive_Backends()
    {
        // A local build must not leak an S3/Azure/GCS key prefix.
        var plan = Sccache.Start(FakeTool(), s => s.WithStorage(b => b
            .SetLocal("/tmp/sccache").SetWorkerScope("agent-3")));
        Assert.False(plan.Environment.ContainsKey("SCCACHE_S3_KEY_PREFIX"));
        Assert.False(plan.Environment.ContainsKey("SCCACHE_AZURE_KEY_PREFIX"));
        Assert.False(plan.Environment.ContainsKey("SCCACHE_GCS_KEY_PREFIX"));
    }

    [Fact]
    public void WorkerScope_Discriminator_Honors_TampWorkerId_And_Is_Stable_Per_Worktree()
    {
        // Explicit id wins and is sanitized.
        Assert.Equal("agent-pool-3", WorkerScope.Discriminator(getEnv: k => k == "TAMP_WORKER_ID" ? "agent:pool/3" : null));

        // No explicit id → stable hash of the worktree path; same path → same token, different path → different.
        var a = WorkerScope.Discriminator(getEnv: _ => null, worktree: "/repos/wt-a");
        var a2 = WorkerScope.Discriminator(getEnv: _ => null, worktree: "/repos/wt-a");
        var b = WorkerScope.Discriminator(getEnv: _ => null, worktree: "/repos/wt-b");
        Assert.Equal(a, a2);
        Assert.NotEqual(a, b);
        Assert.StartsWith("w-", a);
    }
}
