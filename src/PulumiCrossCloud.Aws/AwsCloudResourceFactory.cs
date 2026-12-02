using System.Collections.Immutable;
using Pulumi;
using Pulumi.Aws.Ec2;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.Aws;

public class AwsCloudResourceFactory
    : CloudResourceFactory<AwsFargateOptions>,
        IFixedMachineFactory<InstanceArgs>,
        IKubernetesClusterFactory<Pulumi.Aws.Eks.ClusterArgs>
{
    private readonly Pulumi.Aws.Provider? _awsProvider;

    public AwsCloudResourceFactory(Pulumi.Aws.Provider? provider = null)
        : base(CloudProvider.AWS)
    {
        _awsProvider = provider;
    }

    public AwsKubernetesCluster CreateKubernetesCluster(
        string name,
        Pulumi.Aws.Eks.ClusterArgs args,
        CustomResourceOptions? options = null
    ) => CreateKubernetesCluster(name, args, options, null);

    public AwsKubernetesCluster CreateKubernetesCluster(
        string name,
        Pulumi.Aws.Eks.ClusterArgs args,
        CustomResourceOptions? options,
        AwsEksExecAuthOptions? execAuth
    )
    {
        var resourceOptions = CustomResourceOptions.Merge(
            new CustomResourceOptions { Provider = _awsProvider },
            options
        );
        return new AwsKubernetesCluster(
            name,
            new Pulumi.Aws.Eks.Cluster(name, args, resourceOptions),
            execAuth
        );
    }

    IKubernetesCluster IKubernetesClusterFactory<Pulumi.Aws.Eks.ClusterArgs>.CreateKubernetesCluster(
        string name,
        Pulumi.Aws.Eks.ClusterArgs args,
        CustomResourceOptions? options
    ) => CreateKubernetesCluster(name, args, options);

    /// <summary>Creates one EC2 instance, using per-machine provider options over the factory default.</summary>
    /// <remarks>PublicAddresses exposes the instance resource's primary public IPv4 address
    /// when assigned. Read additional interface and IPv6 addresses from their networking resources.</remarks>
    public IFixedMachine CreateMachine(
        string name,
        InstanceArgs args,
        CustomResourceOptions? options = null
    )
    {
        var resourceOptions = CustomResourceOptions.Merge(
            new CustomResourceOptions { Provider = _awsProvider },
            options
        );
        return new Ec2Machine(name, new Instance(name, args, resourceOptions));
    }

    private sealed class Ec2Machine(string name, Instance instance) : IFixedMachine
    {
        public string Name => name;
        public Output<string> Arn => instance.Arn;
        public CloudProvider Provider => CloudProvider.AWS;
        public Output<ImmutableArray<string>> PublicAddresses { get; } =
            instance.PublicIp.Apply(ip =>
                string.IsNullOrWhiteSpace(ip)
                    ? ImmutableArray<string>.Empty
                    : ImmutableArray.Create(ip)
            );
    }

    public override ISecret CreateSecret(
        string name,
        string value,
        bool ignoreChangesAfterCreate = false
    )
    {
        return new AwsSecret(name, value, ignoreChangesAfterCreate, _awsProvider);
    }

    public override IContainerRegistry CreateContainerRegistry(
        string name,
        bool createDefaultImage = true
    )
    {
        return new AwsContainerRegistry(name, createDefaultImage, _awsProvider);
    }

    public override IContainerImage CreateContainerImage(string name, IContainerRegistry registry)
    {
        return new AwsContainerImage(name, registry);
    }

    public override ICompute CreateCompute(
        string name,
        IContainerRegistry registry,
        string? imageName = null,
        string imageTag = "latest",
        IContainerImage? containerImage = null,
        ComputeServiceType? serviceType = null,
        AwsFargateOptions? providerOptions = null
    )
    {
        if (serviceType is null)
            serviceType = ComputeServiceType.Fargate;

        return serviceType switch
        {
            ComputeServiceType.Fargate => new AwsFargateCompute(
                name,
                registry,
                imageName,
                imageTag,
                containerImage,
                providerOptions,
                _awsProvider
            ),
            _ => throw new ArgumentException($"Unsupported AWS service type: {serviceType}"),
        };
    }

    public override IRole CreateRole(string name, string assumeRolePolicy)
    {
        return new AwsRole(name, assumeRolePolicy, _awsProvider);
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
        return new AwsBucket(
            name,
            isPublic,
            cdn,
            versioningEnabled,
            corsRules,
            indexDocument,
            _awsProvider
        );
    }

    public override IDnsZone CreateDnsZone(string name, string domainName)
    {
        return new AwsDnsZone(name, domainName, _awsProvider);
    }

    public override IDnsZone LookupDnsZone(string name, string zoneName)
    {
        return AwsDnsZone.Lookup(name, zoneName, _awsProvider);
    }

    public override IPostgresDatabase CreatePostgresDatabase(
        string name,
        IPostgresOptions? options = null
    )
    {
        return new AwsPostgresDatabase(name, options, _awsProvider);
    }

    public override IQueueEndpoint CreateQueue(string name, QueueArgs? args = null)
    {
        return new AwsSqsQueue(name, args, _awsProvider);
    }

    public override ITopicEndpoint CreateTopic(string name, TopicArgs? args = null)
    {
        return new AwsSnsTopic(name, args, _awsProvider);
    }

    public override IStreamEndpoint CreateStream(string name, StreamArgs? args = null)
    {
        return new AwsKinesisStream(name, args, _awsProvider);
    }

    public override ISearchDatabase CreateSearchDatabase(
        string name,
        SearchDatabaseType type,
        ISearchDatabaseOptions? options = null
    )
    {
        return new AwsSearchDatabase(name, type, options, _awsProvider);
    }
}
