using Pulumi;

namespace PulumiCrossCloud.BetterStack;

/// <summary>Shared Better Stack database provisioning and credential lookup settings.</summary>
public sealed class BetterStackDatabaseSettings
{
    internal HttpClient? CredentialClient { get; init; }

    /// <summary>Falls back to betterstack:teamId or BETTERSTACK_TEAM_ID.</summary>
    public Input<string>? TeamId { get; init; }

    /// <summary>Zone slug, for example us-west-2a. Falls back to the Better Stack provider configuration.</summary>
    public string? AvailabilityZone { get; init; }

    /// <summary>Falls back to betterstack:apiToken or BETTERSTACK_API_TOKEN.</summary>
    public Input<string>? ApiToken { get; init; }

    /// <summary>Custom API base URL for the native provider and credential reads.</summary>
    public string? Endpoint { get; init; }

    /// <summary>Use this configured provider for provisioning and credential reads.</summary>
    public Pulumi.BetterStack.Provider? Provider { get; init; }

    /// <summary>Private network IDs for databases created via the portable factory methods.</summary>
    public InputList<string> NetworkIds { get; init; } = [];

    /// <summary>Protect portable PostgreSQL and Valkey instances from deletion or replacement.</summary>
    public bool DeletionProtection { get; init; } = true;

    /// <summary>Default Postgres plan for the portable factory.</summary>
    public string PostgresType { get; init; } = "PG1";

    /// <summary>Default Valkey plan for the portable factory.</summary>
    public string ValkeyType { get; init; } = "VK1";
}
