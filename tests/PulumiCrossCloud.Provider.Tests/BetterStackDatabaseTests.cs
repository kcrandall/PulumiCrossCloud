using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Pulumi;
using Pulumi.Testing;
using PulumiCrossCloud.BetterStack;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.Provider.Tests;

public class BetterStackDatabaseTests
{
    [Theory]
    [InlineData(
        "postgres",
        "PG1",
        "db.internal",
        5432,
        "postgresql://admin:admin-password@db.internal:5432/app?sslmode=verify-full",
        "admin-password"
    )]
    [InlineData(
        "valkey",
        "VK1",
        "db.public",
        6380,
        "rediss://default:cache-token@db.public:6380",
        "cache-token"
    )]
    [InlineData(
        "mysql",
        "MY1",
        "db.public",
        3306,
        "mysql://admin:admin-password@db.public:3306/defaultdb?ssl-mode=VERIFY_IDENTITY",
        "admin-password"
    )]
    [InlineData(
        "clickhouse",
        "CH1",
        "db.internal",
        9440,
        "clickhouse://admin:admin-password@db.internal:9440/defaultdb?secure=true",
        "admin-password"
    )]
    public async Task UsesNativeInstanceAndReadsSecretCredentialsOnce(
        string engine,
        string plan,
        string host,
        int port,
        string expectedUri,
        string expectedPassword
    )
    {
        var mocks = new DatabaseMocks(engine);
        var transport = new CredentialHandler(engine);
        using var client = new HttpClient(transport);
        string? actualHost = null,
            actualPassword = null,
            actualUri = null;
        int actualPort = 0;
        Output<string>? credentialUri = null;
        Output<string>? password = null;

        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                var factory = new BetterStackCloudResourceFactory
                {
                    DatabaseSettings = new()
                    {
                        TeamId = "team",
                        ApiToken = "secret-token",
                        AvailabilityZone = "us-west-2a",
                        NetworkIds = { "my-network" },
                        CredentialClient = client,
                    },
                };
                IDatabase db = engine switch
                {
                    "postgres" => factory.CreatePostgresDatabase(
                        "db",
                        new PostgresOptions { InitialDatabaseName = "app", MajorVersion = 19 }
                    ),
                    "valkey" => factory.CreateValkeyInstance(
                        "db",
                        new()
                        {
                            Name = "db",
                            TeamId = "team",
                            Type = plan,
                            PublicAccess = true,
                        }
                    ),
                    "mysql" => factory.CreateMySqlDatabase(
                        "db",
                        new()
                        {
                            Name = "db",
                            TeamId = "team",
                            Type = plan,
                            PublicAccess = true,
                        }
                    ),
                    _ => factory.CreateClickHouseDatabase(
                        "db",
                        new()
                        {
                            Name = "db",
                            TeamId = "team",
                            Type = plan,
                        }
                    ),
                };
                if (engine == "mysql")
                    Assert.IsAssignableFrom<IMySqlDatabase>(db);
                if (engine == "clickhouse")
                    Assert.IsAssignableFrom<IClickHouseDatabase>(db);
                credentialUri = db.ConnectionString;
                password = db.Password;
                db.Host.Apply(value => actualHost = value);
                db.Port.Apply(value => actualPort = value);
                credentialUri.Apply(value => actualUri = value);
                password.Apply(value => actualPassword = value);
            }
        );

        var created = Assert.Single(mocks.Instances);
        Assert.Equal(plan, created.Inputs["type"]);
        if (engine == "postgres")
        {
            Assert.Equal("19", created.Inputs["engineVersion"]);
            Assert.Equal("app", created.Inputs["database"]);
            Assert.Contains(
                "my-network",
                Assert.IsAssignableFrom<IEnumerable<object>>(created.Inputs["networkIds"])
            );
        }
        Assert.Equal(host, actualHost);
        Assert.Equal(port, actualPort);
        Assert.Equal(expectedPassword, actualPassword);
        Assert.Equal(expectedUri, actualUri);
        Assert.True(await Output.IsSecretAsync(credentialUri!));
        Assert.True(await Output.IsSecretAsync(password!));
        Assert.Equal(
            $"https://us-west-2a.betterstackcloud.com/v1/{engine}/db-id/credentials",
            Assert.Single(transport.Requests)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PortablePostgresUsesTheVendorDefaultWhenNoVersionIsRequested(bool omitOptions)
    {
        var mocks = new DatabaseMocks("postgres");
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                var factory = new BetterStackCloudResourceFactory { DatabaseSettings = Settings() };
                factory.CreatePostgresDatabase("db", omitOptions ? null : new PostgresOptions());
            }
        );
        var db = Assert.Single(mocks.Instances);
        Assert.DoesNotContain("engineVersion", db.Inputs.Keys);
        Assert.Equal(true, db.Inputs["deletionProtection"]);
    }

    [Fact]
    public async Task PrivateCacheUsesConfiguredNetworkAndLifecycleAndReturnsNullableCa()
    {
        var mocks = new DatabaseMocks("valkey");
        var transport = new CredentialHandler(
            "valkey",
            cacheIsPublic: false,
            HttpStatusCode.TooManyRequests
        );
        using var client = new HttpClient(transport);
        string? uri = null;
        string? ca = "unset";
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                var factory = new BetterStackCloudResourceFactory
                {
                    DatabaseSettings = new()
                    {
                        TeamId = "team",
                        ApiToken = "secret-token",
                        AvailabilityZone = "us-west-2a",
                        NetworkIds = Output.Create(new[] { "cache-network" }),
                        DeletionProtection = false,
                        ValkeyType = "VK2",
                        CredentialClient = client,
                    },
                };
                var cache = factory.CreateMemoryCache(
                    "cache",
                    new MemoryCacheOptions { Version = "9.1" }
                );
                cache.ConnectionString.Apply(value => uri = value);
                cache.CaCertificate.Apply(value => ca = value);
            }
        );
        var db = Assert.Single(mocks.Instances);
        Assert.Equal("VK2", db.Inputs["type"]);
        Assert.Equal("9.1", db.Inputs["engineVersion"]);
        Assert.Equal(false, db.Inputs["deletionProtection"]);
        Assert.Contains(
            "cache-network",
            Assert.IsAssignableFrom<IEnumerable<object>>(db.Inputs["networkIds"])
        );
        Assert.Equal("redis://default:cache-token@db.internal:6379", uri);
        Assert.Null(ca);
        Assert.Equal(2, transport.Requests.Count);
    }

    [Theory]
    [InlineData("postgres")]
    [InlineData("valkey")]
    public async Task PortablePrivateDatabaseRequiresANetwork(string engine)
    {
        var mocks = new DatabaseMocks(engine);
        var error = await Assert.ThrowsAnyAsync<Exception>(() =>
            Deployment.TestAsync(
                mocks,
                new TestOptions { IsPreview = false },
                () =>
                {
                    var factory = new BetterStackCloudResourceFactory
                    {
                        DatabaseSettings = new()
                        {
                            TeamId = "team",
                            AvailabilityZone = "us-west-2a",
                            ApiToken = "test",
                        },
                    };
                    if (engine == "postgres")
                        factory.CreatePostgresDatabase("db");
                    else
                        factory.CreateMemoryCache("cache");
                }
            )
        );
        Assert.Contains("at least one private network", error.ToString());
        Assert.Empty(mocks.Instances);
    }

    [Fact]
    public async Task CredentialLookupDoesNotIncludeSensitiveResponseBodyInErrors()
    {
        var transport = new CredentialHandler("postgres", firstStatus: HttpStatusCode.Forbidden);
        using var client = new HttpClient(transport);
        var error = await Assert.ThrowsAnyAsync<Exception>(() =>
            Deployment.TestAsync(
                new DatabaseMocks("postgres"),
                new TestOptions { IsPreview = false },
                () =>
                {
                    var factory = new BetterStackCloudResourceFactory
                    {
                        DatabaseSettings = Settings(client),
                    };
                    _ = factory.CreatePostgresDatabase("db").Password;
                }
            )
        );
        Assert.Contains("HTTP 403", error.ToString());
        Assert.DoesNotContain("private-service-detail", error.ToString());
        Assert.DoesNotContain("secret-token", error.ToString());
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task RetriesAConnectionFailureWhenReadingThePostgresCa()
    {
        var handler = new CredentialHandler("postgres", failFirstConnection: true);
        using var client = new HttpClient(handler);
        string? certificate = null;
        await Deployment.TestAsync(
            new DatabaseMocks("postgres"),
            new TestOptions { IsPreview = false },
            () =>
            {
                var database = new BetterStackCloudResourceFactory
                {
                    DatabaseSettings = Settings(client),
                }.CreatePostgresDatabase("app");
                database.CaCertificate.Apply(value => certificate = value);
            }
        );
        Assert.Equal("certificate", certificate);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task UsesCustomEndpointForDatabaseAndCredentialReads(
        bool preview,
        bool explicitProvider
    )
    {
        const string endpoint = "https://api.example.test/cloud";
        var transport = new CredentialHandler("postgres");
        using var client = new HttpClient(transport);
        var mocks = new DatabaseMocks("postgres");
        bool resolved = false;
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = preview },
            () =>
            {
                var provider = explicitProvider
                    ? new Pulumi.BetterStack.Provider(
                        "cloud",
                        new() { Endpoint = endpoint, ApiToken = "secret-token" }
                    )
                    : null;
                var factory = new BetterStackCloudResourceFactory
                {
                    DatabaseSettings = new()
                    {
                        Provider = provider,
                        Endpoint = explicitProvider ? null : endpoint,
                        ApiToken = "secret-token",
                        CredentialClient = client,
                    },
                };
                var database = factory.CreatePostgresInstance(
                    "db",
                    new()
                    {
                        Name = "db",
                        TeamId = "team",
                        Type = "PG1",
                    }
                );
                database.Password.Apply(password => resolved = password.Length > 0);
            }
        );
        Assert.Equal(endpoint, mocks.ProviderEndpoint);
        Assert.Equal(!preview, resolved);
        if (preview)
            Assert.Empty(transport.Requests);
        else
            Assert.Equal(
                endpoint + "/v1/postgres/db-id/credentials",
                Assert.Single(transport.Requests)
            );
    }

    [Fact]
    public async Task RejectsUnsupportedPolicyGrants()
    {
        await Deployment.TestAsync(
            new DatabaseMocks("postgres"),
            new TestOptions { IsPreview = false },
            () =>
            {
                var factory = new BetterStackCloudResourceFactory { DatabaseSettings = Settings() };
                var pg = factory.CreatePostgresDatabase("db");
                var cache = factory.CreateMemoryCache("cache");
                Assert.Empty(pg.GetPolicy());
                Assert.Empty(cache.GetPolicy());
                Assert.Throws<NotSupportedException>(() => pg.GetPolicy(PostgresPermissions.Read));
                Assert.Throws<NotSupportedException>(() =>
                    cache.GetPolicy(MemoryCachePermissions.Read)
                );
            }
        );
    }

    private static BetterStackDatabaseSettings Settings(HttpClient? client = null) =>
        new()
        {
            TeamId = "team",
            ApiToken = "secret-token",
            AvailabilityZone = "us-west-2a",
            NetworkIds = { "app-network" },
            CredentialClient = client,
        };

    private sealed class DatabaseMocks(string engine) : IMocks
    {
        internal string? ProviderEndpoint { get; private set; }
        internal ConcurrentQueue<MockResourceArgs> Instances { get; } = new();

        public Task<(string? id, object state)> NewResourceAsync(MockResourceArgs args)
        {
            var state = args.Inputs.ToDictionary();
            if (
                args.Type == "pulumi:providers:betterstack"
                && args.Inputs.TryGetValue("endpoint", out var endpoint)
            )
                ProviderEndpoint = (string)endpoint;
            if (args.Type?.StartsWith("betterstack:index/", StringComparison.Ordinal) == true)
            {
                Instances.Enqueue(args);
                state.TryAdd("publicAccess", false);
                state["endpoint"] = new Dictionary<string, object>
                {
                    ["hostname"] = "db.internal",
                    ["publicHostname"] = "db.public",
                    ["port"] = engine switch
                    {
                        "mysql" => 3306,
                        "valkey" => 6379,
                        _ => 5432,
                    },
                    ["tlsPort"] = 6380,
                    ["ports"] = new Dictionary<string, object> { ["nativeTls"] = 9440 },
                };
            }
            return Task.FromResult<(string?, object)>(("db-id", state));
        }

        public Task<object> CallAsync(MockCallArgs args) => throw new NotSupportedException();
    }

    private sealed class CredentialHandler(
        string engine,
        bool cacheIsPublic = true,
        HttpStatusCode firstStatus = HttpStatusCode.OK,
        bool failFirstConnection = false
    ) : HttpMessageHandler
    {
        internal ConcurrentQueue<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("Bearer secret-token", request.Headers.Authorization?.ToString());
            Requests.Enqueue(request.RequestUri!.AbsoluteUri);
            if (Requests.Count == 1 && failFirstConnection)
                throw new HttpRequestException(
                    HttpRequestError.ConnectionError,
                    "Temporary connection failure."
                );
            if (Requests.Count == 1 && firstStatus != HttpStatusCode.OK)
            {
                var error = new HttpResponseMessage(firstStatus)
                {
                    Content = new StringContent("private-service-detail"),
                };
                error.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
                    TimeSpan.Zero
                );
                return Task.FromResult(error);
            }

            var credentials = new Dictionary<string, string?>
            {
                ["user"] = "admin",
                ["password"] = "admin-password",
                ["database"] = "defaultdb",
                ["ca_certificate"] = "certificate",
            };
            switch (engine)
            {
                case "valkey":
                    credentials.Remove("password");
                    credentials.Remove("database");
                    credentials["user"] = "default";
                    credentials["auth_token"] = "cache-token";
                    credentials["uri"] = "valkey://default:cache-token@db.internal:6379";
                    credentials["tls_uri"] = cacheIsPublic
                        ? "valkeys://default:cache-token@db.public:6380"
                        : null;
                    credentials["ca_certificate"] = cacheIsPublic ? "certificate" : null;
                    break;
                case "postgres":
                    credentials["uri"] =
                        "postgresql://admin:admin-password@db.internal:5432/defaultdb?sslmode=verify-full";
                    break;
                case "mysql":
                    credentials["public_uri"] =
                        "mysql://admin:admin-password@db.public:3306/defaultdb?ssl-mode=VERIFY_IDENTITY";
                    break;
                case "clickhouse":
                    credentials["uri"] =
                        "clickhouse://admin:admin-password@db.internal:9440/defaultdb?secure=true";
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(engine));
            }
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(credentials),
                }
            );
        }
    }
}
