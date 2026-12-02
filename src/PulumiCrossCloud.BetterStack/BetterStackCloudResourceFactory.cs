using System.Collections.Immutable;
using Pulumi;
using Pulumi.BetterStack;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.BetterStack;

/// <summary>Provisions fixed machines and container workloads on Better Stack Cloud.</summary>
public sealed partial class BetterStackCloudResourceFactory
    : CloudResourceFactory<BetterStackKubernetesOptions>,
        IFixedMachineFactory<ServerArgs>,
        IKubernetesClusterFactory<BetterStackKubernetesClusterArgs>
{
    private readonly Pulumi.Kubernetes.Provider? _kubernetesProvider;

    public BetterStackCloudResourceFactory()
        : base(CloudProvider.BetterStack) { }

    /// <summary>Targets the Better Stack Kubernetes cluster selected by the supplied provider.</summary>
    public BetterStackCloudResourceFactory(Pulumi.Kubernetes.Provider kubernetesProvider)
        : this()
    {
        _kubernetesProvider =
            kubernetesProvider ?? throw new ArgumentNullException(nameof(kubernetesProvider));
    }

    /// <summary>Creates the managed cluster and initial worker pool for Kubernetes workloads.</summary>
    public BetterStackKubernetesCluster CreateKubernetesCluster(string name, BetterStackKubernetesClusterArgs args, CustomResourceOptions? options = null)
        => new(name, args.Cluster, args.ServerType, args.NodeCount, options, args.Kubeconfig);

    IKubernetesCluster IKubernetesClusterFactory<BetterStackKubernetesClusterArgs>.CreateKubernetesCluster(
        string name, BetterStackKubernetesClusterArgs args, CustomResourceOptions? options)
        => CreateKubernetesCluster(name, args, options);

    /// <inheritdoc />
    public override ICompute CreateCompute(
        string name,
        IContainerRegistry registry,
        string? imageName = null,
        string imageTag = "latest",
        IContainerImage? containerImage = null,
        ComputeServiceType? serviceType = null,
        BetterStackKubernetesOptions? providerOptions = null
    )
    {
        if (serviceType is not (null or ComputeServiceType.BetterStackKubernetes))
            throw new NotSupportedException(
                $"Better Stack does not support compute type {serviceType}."
            );
        if (_kubernetesProvider is null)
            throw new InvalidOperationException(
                "Create the factory with a Kubernetes provider for your Better Stack cluster."
            );
        return new BetterStackKubernetesCompute(
            name,
            registry,
            imageName,
            imageTag,
            containerImage,
            _kubernetesProvider,
            providerOptions ?? new()
        );
    }

    /// <inheritdoc />
    public IFixedMachine CreateMachine(
        string name,
        ServerArgs args,
        CustomResourceOptions? options = null
    ) => new Machine(name, new Server(name, args, options));

    private sealed class Machine(string name, Server server) : IFixedMachine
    {
        public string Name => name;
        public Output<string> Arn => server.Id;
        public CloudProvider Provider => CloudProvider.BetterStack;
        public Output<ImmutableArray<string>> PublicAddresses =>
            server.IpAddresses.Apply(addresses =>
                addresses.Select(address => address.Ip).OfType<string>().ToImmutableArray()
            );
    }
}
