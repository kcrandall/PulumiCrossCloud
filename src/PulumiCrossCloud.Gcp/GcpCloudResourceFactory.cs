using System.Collections.Immutable;
using Pulumi;
using PulumiCrossCloud.Core;
using Compute = global::Pulumi.Gcp.Compute;

namespace PulumiCrossCloud.Gcp;

public class GcpCloudResourceFactory
    : CloudResourceFactory,
        IFixedMachineFactory<Compute.InstanceArgs>,
        IKubernetesClusterFactory<Pulumi.Gcp.Container.ClusterArgs>
{
    private readonly Pulumi.Gcp.Provider? _gcpProvider;

    /// <summary>Make the Kubernetes auth plugin use Application Default Credentials on the deployment runner.</summary>
    public bool UseApplicationDefaultCredentialsForKubernetes { get; init; }

    public GcpCloudResourceFactory(Pulumi.Gcp.Provider? provider = null)
        : base(CloudProvider.GCP)
    {
        _gcpProvider = provider;
    }

    IKubernetesCluster IKubernetesClusterFactory<Pulumi.Gcp.Container.ClusterArgs>.CreateKubernetesCluster(string name, Pulumi.Gcp.Container.ClusterArgs args, CustomResourceOptions? options)
        => CreateKubernetesCluster(name, args, options);

    /// <inheritdoc cref="IKubernetesClusterFactory{TArgs}.CreateKubernetesCluster"/>
    public GcpKubernetesCluster CreateKubernetesCluster(
        string name,
        Pulumi.Gcp.Container.ClusterArgs args,
        CustomResourceOptions? options = null
    )
    {
        var resourceOptions = CustomResourceOptions.Merge(
            new CustomResourceOptions { Provider = _gcpProvider },
            options
        );
        return new GcpKubernetesCluster(
            name,
            new Pulumi.Gcp.Container.Cluster(name, args, resourceOptions),
            UseApplicationDefaultCredentialsForKubernetes
        );
    }

    /// <summary>Creates an individually managed Instance with its native provider arguments.</summary>
    public IFixedMachine CreateMachine(
        string name,
        Compute.InstanceArgs args,
        CustomResourceOptions? options = null
    )
    {
        var resourceOptions = CustomResourceOptions.Merge(
            new CustomResourceOptions { Provider = _gcpProvider },
            options
        );
        return new FixedMachine(name, new Compute.Instance(name, args, resourceOptions));
    }

    private sealed class FixedMachine(string name, Compute.Instance machine) : IFixedMachine
    {
        public string Name => name;
        public CloudProvider Provider => CloudProvider.GCP;
        public Output<string> Arn => machine.Id;
        public Output<ImmutableArray<string>> PublicAddresses { get; } =
            machine.NetworkInterfaces.Apply(GetPublicAddresses);

        private static ImmutableArray<string> GetPublicAddresses(
            ImmutableArray<Compute.Outputs.InstanceNetworkInterface> interfaces
        )
        {
            var addresses = ImmutableArray.CreateBuilder<string>();
            foreach (var nic in interfaces.AsSpan())
            {
                foreach (var ipv4 in nic.AccessConfigs.AsSpan())
                    if (!string.IsNullOrWhiteSpace(ipv4.NatIp))
                        addresses.Add(ipv4.NatIp);

                foreach (var ipv6 in nic.Ipv6AccessConfigs.AsSpan())
                    if (!string.IsNullOrWhiteSpace(ipv6.ExternalIpv6))
                        addresses.Add(ipv6.ExternalIpv6);
            }
            return addresses.ToImmutable();
        }
    }

    public override ISecret CreateSecret(
        string name,
        string value,
        bool ignoreChangesAfterCreate = false
    )
    {
        return new GcpSecret(name, value, ignoreChangesAfterCreate, _gcpProvider);
    }

    public override ISecret CreateSecret(
        string name,
        Output<string> value,
        bool ignoreChangesAfterCreate = false
    )
    {
        return new GcpSecret(name, value, ignoreChangesAfterCreate, _gcpProvider);
    }

    public override IContainerRegistry CreateContainerRegistry(
        string name,
        bool createDefaultImage = false
    )
    {
        return new GcpContainerRegistry(name, createDefaultImage, _gcpProvider);
    }

    public override IContainerImage CreateContainerImage(string name, IContainerRegistry registry)
    {
        return new GcpContainerImage(name, registry);
    }

    public override ICompute CreateCompute(
        string name,
        IContainerRegistry registry,
        string? imageName = null,
        string imageTag = "latest",
        IContainerImage? containerImage = null,
        ComputeServiceType? serviceType = null
    )
    {
        if (serviceType is null)
            serviceType = ComputeServiceType.CloudRun;

        return serviceType switch
        {
            ComputeServiceType.CloudRun => new GcpCloudRunCompute(
                name,
                registry,
                imageName,
                imageTag,
                containerImage,
                null,
                _gcpProvider
            ),
            _ => throw new ArgumentException($"Unsupported GCP service type: {serviceType}"),
        };
    }

    public override IRole CreateRole(string name, string assumeRolePolicy)
    {
        // GCP doesn't have assume role policies like AWS
        // Create a service account instead, which is the GCP equivalent
        return new GcpServiceAccount(name, provider: _gcpProvider);
    }

    public override IBucket CreateBucket(
        string name,
        bool isPublic = false,
        BucketCdnConfiguration? cdn = null,
        bool versioningEnabled = false,
        IEnumerable<CorsRule>? corsRules = null,
        string? indexDocument = null
    )
    {
        return new GcpBucket(
            name,
            isPublic,
            cdn,
            versioningEnabled,
            corsRules,
            indexDocument,
            _gcpProvider
        );
    }

    public override IDnsZone CreateDnsZone(string name, string domainName)
    {
        return new GcpDnsZone(name, domainName, _gcpProvider);
    }

    public override IDnsZone LookupDnsZone(string name, string zoneName)
    {
        return GcpDnsZone.Lookup(name, zoneName, _gcpProvider);
    }

    public override IPostgresDatabase CreatePostgresDatabase(
        string name,
        IPostgresOptions? options = null
    )
    {
        return new GcpPostgresDatabase(name, options, _gcpProvider);
    }

    public override IQueueEndpoint CreateQueue(string name, QueueArgs? args = null)
    {
        return new GcpPubSubSubscription(name, args, _gcpProvider);
    }

    public override ITopicEndpoint CreateTopic(string name, TopicArgs? args = null)
    {
        return new GcpPubSubTopic(name, args, _gcpProvider);
    }

    public override IStreamEndpoint CreateStream(string name, StreamArgs? args = null)
    {
        return new GcpPubSubStream(name, args, _gcpProvider);
    }
}
