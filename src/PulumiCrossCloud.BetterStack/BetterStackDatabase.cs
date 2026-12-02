using System.Text.Json;
using Pulumi;
using Pulumi.BetterStack;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.BetterStack;

internal sealed record DatabaseEndpoint(
    string? PrivateHost,
    string? PublicHost,
    int? PrivatePort,
    int? PublicPort
);

/// <summary>A managed database whose connection data comes from Better Stack's zone-scoped credentials API.</summary>
public abstract class BetterStackDatabase : IDatabase
{
    private readonly Lazy<Output<JsonElement>> _credentials;
    private readonly Output<bool> _publicAccess;
    private readonly Output<DatabaseEndpoint> _endpoint;
    private readonly string _publicUriKey;
    private readonly string _passwordKey;

    internal BetterStackDatabase(
        string name,
        CustomResource resource,
        DatabaseAccess access,
        Output<bool> publicAccess,
        Output<DatabaseEndpoint> endpoint,
        string publicUriKey = "public_uri",
        string passwordKey = "password"
    )
    {
        Name = name;
        Arn = resource.Id;
        _publicAccess = publicAccess;
        _endpoint = endpoint;
        _publicUriKey = publicUriKey;
        _passwordKey = passwordKey;
        _credentials = new(() => access.ReadCredentials(resource.Id));
    }

    public string Name { get; }
    public Output<string> Arn { get; }
    public CloudProvider Provider => CloudProvider.BetterStack;
    public Output<string> Username => Credential("user");
    public Output<string> Password => Credential(_passwordKey);
    public virtual Output<string> ConnectionString =>
        Output
            .Tuple(_credentials.Value, _publicAccess)
            .Apply(values => Required(values.Item1, values.Item2 ? _publicUriKey : "uri"));
    public Output<string> Host =>
        Output
            .Tuple(_endpoint, _publicAccess)
            .Apply(values =>
                (values.Item2 ? values.Item1.PublicHost : values.Item1.PrivateHost)
                ?? throw new InvalidOperationException(
                    "Better Stack has not assigned the selected database hostname."
                )
            );
    public Output<int> Port =>
        Output
            .Tuple(_endpoint, _publicAccess)
            .Apply(values =>
                (values.Item2 ? values.Item1.PublicPort : values.Item1.PrivatePort)
                ?? throw new InvalidOperationException(
                    "Better Stack has not assigned the selected database port."
                )
            );

    /// <summary>PEM CA certificate supplied by Better Stack for verifying the server's TLS certificate.</summary>
    public Output<string?> CaCertificate =>
        _credentials.Value.Apply(values => values.GetProperty("ca_certificate").GetString());

    internal Output<string> Credential(string key) =>
        _credentials.Value.Apply(values => Required(values, key));

    private static string Required(JsonElement values, string key) =>
        values.TryGetProperty(key, out var field)
        && field.ValueKind == JsonValueKind.String
        && field.GetString() is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException(
                $"Better Stack did not return the requested credential field '{key}'."
            );
}

/// <summary>Common relational database interface for Better Stack's PostgreSQL, MySQL and ClickHouse instances.</summary>
public class BetterStackRelationalDatabase : BetterStackDatabase, IRelationalDatabase
{
    internal BetterStackRelationalDatabase(
        string name,
        CustomResource resource,
        DatabaseAccess access,
        Output<bool> publicAccess,
        Output<DatabaseEndpoint> endpoint
    )
        : base(name, resource, access, publicAccess, endpoint) { }

    public virtual Output<string> DatabaseName => Credential("database");
}

/// <summary>Engine-specific connection details for Better Stack MySql.</summary>
public sealed class BetterStackMySqlDatabase : BetterStackRelationalDatabase, IMySqlDatabase
{
    internal BetterStackMySqlDatabase(
        string name,
        CustomResource resource,
        DatabaseAccess access,
        Output<bool> publicAccess,
        Output<DatabaseEndpoint> endpoint
    )
        : base(name, resource, access, publicAccess, endpoint) { }
}

/// <summary>Engine-specific connection details for Better Stack ClickHouse.</summary>
public sealed class BetterStackClickHouseDatabase
    : BetterStackRelationalDatabase,
        IClickHouseDatabase
{
    internal BetterStackClickHouseDatabase(
        string name,
        CustomResource resource,
        DatabaseAccess access,
        Output<bool> publicAccess,
        Output<DatabaseEndpoint> endpoint
    )
        : base(name, resource, access, publicAccess, endpoint) { }
}

/// <summary>A managed PostgreSQL instance and its admin credentials.</summary>
public sealed class BetterStackPostgresDatabase : BetterStackRelationalDatabase, IPostgresDatabase
{
    private readonly Postgres _resource;

    internal BetterStackPostgresDatabase(string name, Postgres resource, DatabaseAccess access)
        : base(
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
        ) => _resource = resource;

    public override Output<string> DatabaseName => _resource.Database;

    // The credentials endpoint picks defaultdb (or the first name alphabetically) when multiple databases exist.
    public override Output<string> ConnectionString =>
        Output
            .Tuple(base.ConnectionString, DatabaseName)
            .Apply(values =>
                new UriBuilder(values.Item1) { Path = Uri.EscapeDataString(values.Item2) }
                    .Uri
                    .AbsoluteUri
            );

    public void EnableExtension(string extensionName) =>
        throw new NotSupportedException(
            "Apply supported PostgreSQL extensions through a SQL migration."
        );

    public IEnumerable<IPolicyStatement> GetPolicy(params PostgresPermissions[] permissions) =>
        permissions.Length == 0
            ? []
            : throw new NotSupportedException(
                "Better Stack PostgreSQL uses database user privileges. Configure privileges with a Better Stack PostgresUser resource."
            );
}

/// <summary>A managed Valkey instance with private or public TLS connection details.</summary>
public sealed class BetterStackValkeyCache : BetterStackDatabase, IMemoryCacheDatabase
{
    internal BetterStackValkeyCache(string name, Valkey resource, DatabaseAccess access)
        : base(
            name,
            resource,
            access,
            resource.PublicAccess,
            resource.Endpoint.Apply(e => new DatabaseEndpoint(
                e.Hostname,
                e.PublicHostname,
                e.Port,
                e.TlsPort
            )),
            "tls_uri",
            "auth_token"
        ) { }

    /// <summary>A Redis-compatible URI. Only the scheme changes, preserving escaped credentials.</summary>
    public override Output<string> ConnectionString =>
        base.ConnectionString.Apply(uri =>
            uri.StartsWith("valkeys://", StringComparison.OrdinalIgnoreCase)
            || uri.StartsWith("valkey://", StringComparison.OrdinalIgnoreCase)
                ? "redis" + uri["valkey".Length..]
                : throw new InvalidOperationException(
                    "Better Stack returned an unexpected Valkey connection URI scheme."
                )
        );

    public IEnumerable<IPolicyStatement> GetPolicy(params MemoryCachePermissions[] permissions) =>
        permissions.Length == 0
            ? []
            : throw new NotSupportedException(
                "Better Stack Valkey authenticates with its default user's AUTH token and does not provide per-role cache grants."
            );
}

internal sealed record DatabaseAccess(
    string Engine,
    BetterStackCredentialReader Reader,
    CustomResourceOptions Options
)
{
    internal Output<JsonElement> ReadCredentials(Output<string> id) =>
        Reader.Read(Engine, id, "credentials");
}
