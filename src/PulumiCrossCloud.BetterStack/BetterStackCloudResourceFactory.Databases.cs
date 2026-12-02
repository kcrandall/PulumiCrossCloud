using System.Globalization;
using Pulumi;
using Pulumi.BetterStack;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.BetterStack;

public sealed partial class BetterStackCloudResourceFactory
{
    /// <summary>Configuration shared by database instances created by this factory.</summary>
    public BetterStackDatabaseSettings DatabaseSettings { get; init; } = new();

    /// <inheritdoc />
    public override BetterStackPostgresDatabase CreatePostgresDatabase(
        string name,
        IPostgresOptions? options = null
    )
    {
        if (
            options?.MinorVersion is not null
            || options?.EnableLogicalReplication == true
            || options?.MasterUsername is not (null or "admin")
        )
            throw new NotSupportedException(
                "Better Stack manages PostgreSQL patch versions, logical replication settings, and the admin username."
            );

        var requestedVersion = options is PostgresOptions portable
            ? portable.RequestedMajorVersion
            : options?.MajorVersion;
        return CreatePostgresInstance(
            name,
            new()
            {
                Name = name,
                TeamId = DatabaseTeamId(),
                Type = DatabaseSettings.PostgresType,
                Database = OptionalInput(options?.InitialDatabaseName),
                EngineVersion = OptionalInput(
                    requestedVersion?.ToString(CultureInfo.InvariantCulture)
                ),
                PublicAccess = options?.PubliclyAccessible ?? false,
                NetworkIds = PortableNetworks(options?.PubliclyAccessible == true),
                DeletionProtection = DatabaseSettings.DeletionProtection,
            },
            options?.Region
        );
    }

    /// <summary>Creates PostgreSQL with native plan, replica, network and protection settings.</summary>
    public BetterStackPostgresDatabase CreatePostgresInstance(
        string name,
        PostgresArgs args,
        string? availabilityZone = null
    )
    {
        var access = DatabaseAccess(name, "postgres", availabilityZone);
        var resource = new Postgres(name, args, access.Options);
        return new BetterStackPostgresDatabase(name, resource, access);
    }

    /// <inheritdoc />
    public override BetterStackValkeyCache CreateMemoryCache(
        string name,
        MemoryCacheOptions? options = null
    ) =>
        CreateValkeyInstance(
            name,
            new()
            {
                Name = name,
                TeamId = DatabaseTeamId(),
                Type = DatabaseSettings.ValkeyType,
                EngineVersion = OptionalInput(options?.Version),
                NetworkIds = PortableNetworks(publicAccess: false),
                DeletionProtection = DatabaseSettings.DeletionProtection,
            },
            options?.Region
        );

    /// <summary>Creates a Valkey cache using Better Stack's native resource arguments.</summary>
    public BetterStackValkeyCache CreateValkeyInstance(
        string name,
        ValkeyArgs args,
        string? availabilityZone = null
    )
    {
        var access = DatabaseAccess(name, "valkey", availabilityZone);
        var resource = new Valkey(name, args, access.Options);
        return new BetterStackValkeyCache(name, resource, access);
    }

    /// <summary>Creates a managed MySQL database using Better Stack's native resource arguments.</summary>
    public BetterStackMySqlDatabase CreateMySqlDatabase(
        string name,
        MySQLArgs args,
        string? availabilityZone = null
    )
    {
        var access = DatabaseAccess(name, "mysql", availabilityZone);
        var resource = new MySQL(name, args, access.Options);
        return new BetterStackMySqlDatabase(
            name,
            resource,
            access,
            resource.PublicAccess,
            resource.Endpoint.Apply(e => new DatabaseEndpoint(
                e.Hostname,
                e.PublicHostname,
                e.Port,
                e.Port
            ))
        );
    }

    /// <summary>Creates a managed ClickHouse database with a native-protocol connection URI.</summary>
    public BetterStackClickHouseDatabase CreateClickHouseDatabase(
        string name,
        ClickHouseArgs args,
        string? availabilityZone = null
    )
    {
        var access = DatabaseAccess(name, "clickhouse", availabilityZone);
        var resource = new ClickHouse(name, args, access.Options);
        return new BetterStackClickHouseDatabase(
            name,
            resource,
            access,
            resource.PublicAccess,
            resource.Endpoint.Apply(e => new DatabaseEndpoint(
                e.Hostname,
                e.PublicHostname,
                e.Ports?.NativeTls,
                e.Ports?.NativeTls
            ))
        );
    }

    private InputList<string> PortableNetworks(bool publicAccess)
    {
        if (publicAccess)
            return DatabaseSettings.NetworkIds;

        return DatabaseSettings
            .NetworkIds.ToOutput()
            .Apply(ids =>
            {
                if (ids.IsDefaultOrEmpty || ids.Any(string.IsNullOrWhiteSpace))
                    throw new ArgumentException(
                        "Set DatabaseSettings.NetworkIds to at least one private network ID for a private database."
                    );
                return ids;
            });
    }

    private static Input<string>? OptionalInput(string? value) =>
        value is null ? null : (Input<string>)value;

    private Input<string> DatabaseTeamId() =>
        DatabaseSettings.TeamId
        ?? OptionalInput(
            new Pulumi.Config("betterstack").Get("teamId")
                ?? Environment.GetEnvironmentVariable("BETTERSTACK_TEAM_ID")
        )
        ?? throw new InvalidOperationException(
            "Set DatabaseSettings.TeamId or betterstack:teamId."
        );

    private DatabaseAccess DatabaseAccess(string name, string engine, string? zone)
    {
        var config = new Pulumi.Config("betterstack");
        var provider = DatabaseSettings.Provider;
        if (provider is null)
        {
            var endpoint =
                DatabaseSettings.Endpoint
                ?? config.Get("endpoint")
                ?? Environment.GetEnvironmentVariable("BETTERSTACK_ENDPOINT");
            var resolvedZone =
                zone
                ?? DatabaseSettings.AvailabilityZone
                ?? config.Get("availabilityZone")
                ?? Environment.GetEnvironmentVariable("BETTERSTACK_AVAILABILITY_ZONE");
            var token =
                DatabaseSettings.ApiToken
                ?? config.GetSecret("apiToken")
                ?? OptionalInput(Environment.GetEnvironmentVariable("BETTERSTACK_API_TOKEN"))
                ?? throw new InvalidOperationException("Supply a Better Stack API token.");
            BetterStackCredentialReader.ResolveBaseUrl(resolvedZone, endpoint);
            provider = new Pulumi.BetterStack.Provider(
                $"{name}-{engine}-provider",
                new()
                {
                    AvailabilityZone = OptionalInput(resolvedZone),
                    ApiToken = Output.CreateSecret(token.ToOutput()),
                    Endpoint = OptionalInput(endpoint),
                }
            );
        }
        return new DatabaseAccess(
            engine,
            BetterStackCredentialReader.FromProvider(provider, DatabaseSettings.CredentialClient),
            new() { Provider = provider }
        );
    }
}
