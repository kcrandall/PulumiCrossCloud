using Pulumi;
using Pulumi.BetterStack;
using PulumiCrossCloud.Core;
using KubernetesProvider = Pulumi.Kubernetes.Provider;

namespace PulumiCrossCloud.BetterStack;

/// <summary>Native cluster settings and the capacity of its initial worker pool.</summary>
public sealed record BetterStackKubernetesClusterArgs(
    KubernetesClusterArgs Cluster,
    Input<string> ServerType,
    Input<int> NodeCount
)
{
    /// <summary>Optional workload credentials, including for clusters inheriting a component provider.</summary>
    public Input<string>? Kubeconfig { get; init; }
}

/// <summary>A Better Stack managed cluster and its worker pool.</summary>
public sealed class BetterStackKubernetesCluster : IKubernetesCluster
{
    private readonly Pulumi.BetterStack.Provider? _provider;
    private readonly bool _inheritsProvider;
    private readonly Lazy<Output<string>> _kubeconfig;
    internal HttpClient? CredentialClient { get; init; }
    public string Name { get; }
    public CloudProvider Provider => CloudProvider.BetterStack;
    public Output<string> Arn => Cluster.Id;
    public Output<string> Kubeconfig => _kubeconfig.Value;
    public KubernetesCluster Cluster { get; }
    public KubernetesNodePool Workers { get; }

    public BetterStackKubernetesCluster(
        string name,
        KubernetesClusterArgs clusterArgs,
        Input<string> serverType,
        Input<int> nodeCount,
        Pulumi.BetterStack.Provider? provider = null
    )
        : this(
            name,
            clusterArgs,
            serverType,
            nodeCount,
            new CustomResourceOptions { Provider = provider }
        ) { }

    internal BetterStackKubernetesCluster(
        string name,
        KubernetesClusterArgs clusterArgs,
        Input<string> serverType,
        Input<int> nodeCount,
        CustomResourceOptions? options,
        Input<string>? kubeconfig = null
    )
    {
        Name = name;
        _provider = (Pulumi.BetterStack.Provider?)options?.Provider;
        _inheritsProvider = options?.Parent != null && _provider == null;
        if (
            _provider == null
            && !_inheritsProvider
            && Environment.GetEnvironmentVariable("BETTERSTACK_ENDPOINT")
                is { Length: > 0 } envEndpoint
        )
        {
            var config = new Pulumi.Config("betterstack");
            if (config.Get("endpoint") is null)
            {
                var providerArgs = new ProviderArgs { Endpoint = envEndpoint };
                if (config.Get("availabilityZone") is string zone)
                    providerArgs.AvailabilityZone = zone;
                if (config.GetSecret("apiToken") is { } token)
                    providerArgs.ApiToken = token;
                if (config.Get("teamId") is string team)
                    providerArgs.TeamId = team;
                _provider = new Pulumi.BetterStack.Provider($"{name}-provider", providerArgs);
                options = CustomResourceOptions.Merge(options, new() { Provider = _provider });
            }
        }
        _kubeconfig = new(() => kubeconfig is null ? ReadKubeconfig() : SecretKubeconfig(kubeconfig));
        Cluster = new KubernetesCluster(name, clusterArgs, options);
        Workers = new KubernetesNodePool(
            $"{name}-workers",
            new()
            {
                KubernetesClusterId = Cluster.Id,
                Name = serverType.Apply(type => $"workers-{type.ToLowerInvariant()}"),
                ServerType = serverType,
                NodeCount = nodeCount,
            },
            new() { Parent = Cluster, Provider = _provider }
        );
    }

    /// <summary>Fetches this cluster's admin kubeconfig from the zone API and configures workloads in the same update.</summary>
    public KubernetesProvider CreateProvider(string name) => CreateProvider(name, Kubeconfig);

    private Output<string> ReadKubeconfig()
    {
        if (_inheritsProvider)
            throw new InvalidOperationException(
                "For a parented cluster, specify options.Provider or pass kubeconfig to CreateProvider."
            );
        var clusterId = Output.Tuple(Cluster.Id, Workers.Id).Apply(ids => ids.Item1);
        return BetterStackCredentialReader
            .FromProvider(_provider, CredentialClient)
            .Read("kubernetes-clusters", clusterId, "kubeconfig")
            .Apply(json =>
                json.GetProperty("kubeconfig").GetString()
                ?? throw new InvalidOperationException("Better Stack returned an empty kubeconfig.")
            );
    }

    /// <summary>Connect using the contents of the kubeconfig downloaded for this cluster.</summary>
    public KubernetesProvider CreateProvider(string name, Input<string> kubeconfig)
    {
        ArgumentNullException.ThrowIfNull(kubeconfig);
        return new KubernetesProvider(
            name,
            new() { KubeConfig = SecretKubeconfig(kubeconfig), ClusterIdentifier = Arn },
            new() { Parent = Cluster, DependsOn = { Workers } }
        );
    }

    private static Output<string> SecretKubeconfig(Input<string> kubeconfig) =>
        Output.CreateSecret(kubeconfig.Apply(value =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value, nameof(kubeconfig));
            return value;
        }));
}
