using System.Collections.Immutable;
using Pulumi;
using Pulumi.Fly;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.Fly;

public sealed class FlyCloudResourceFactory
    : CloudResourceFactory,
        IFixedMachineFactory<MachineArgs>
{
    private readonly string _orgSlug;
    private readonly string _region;
    private readonly global::Pulumi.Fly.Provider? _flyProvider;

    public FlyCloudResourceFactory(
        string orgSlug = "personal",
        string region = "iad",
        string? apiToken = null,
        string? flyctlPath = null
    )
        : base(CloudProvider.Fly)
    {
        _orgSlug = orgSlug;
        _region = region;
        var providerArgs = new global::Pulumi.Fly.ProviderArgs { OrgSlug = orgSlug };
        if (apiToken is not null)
            providerArgs.ApiToken = apiToken;

        if (flyctlPath is not null)
            providerArgs.FlyctlPath = flyctlPath;

        _flyProvider = new global::Pulumi.Fly.Provider("fly-provider", providerArgs);
    }

    /// <summary>Creates one Fly Machine in the app and region specified by its native arguments.</summary>
    public IFixedMachine CreateMachine(
        string name,
        MachineArgs args,
        CustomResourceOptions? options = null
    )
    {
        var resourceOptions = CustomResourceOptions.Merge(
            new CustomResourceOptions { Provider = _flyProvider },
            options
        );
        return new FixedMachine(name, new Machine(name, args, resourceOptions));
    }

    private sealed class FixedMachine(string name, Machine machine) : IFixedMachine
    {
        public string Name => name;
        public Output<string> Arn => machine.Id;
        public CloudProvider Provider => CloudProvider.Fly;

        // Fly assigns public service addresses to the app. The individual machine has a private IP.
        public Output<ImmutableArray<string>> PublicAddresses { get; } =
            Output.Create(ImmutableArray<string>.Empty);
    }

    /// <summary>References an existing FKS cluster by its Fly cluster name.</summary>
    /// <param name="name">The cluster name accepted by flyctl.</param>
    /// <param name="kubeconfig">Contents of the file produced by <c>fly ext k8s save-kubeconfig</c>.</param>
    public IKubernetesCluster ReferenceKubernetesCluster(string name, Input<string> kubeconfig)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(kubeconfig);
        return new ExistingKubernetesCluster(name, kubeconfig);
    }

    private sealed class ExistingKubernetesCluster(string name, Input<string> kubeconfig)
        : IKubernetesCluster
    {
        public string Name => name;
        public Output<string> Arn { get; } = Output.Create(name);
        public CloudProvider Provider => CloudProvider.Fly;
        public Output<string> Kubeconfig { get; } = Output.CreateSecret((Output<string>)kubeconfig);
    }

    public override ISecret CreateSecret(
        string name,
        string value,
        bool ignoreChangesAfterCreate = false
    ) => new FlySecret(name, name, value, ignoreChangesAfterCreate, _flyProvider);

    public ISecret CreateAppSecret(
        string name,
        string appName,
        string value,
        bool ignoreChangesAfterCreate = false
    ) => new FlySecret(name, appName, value, ignoreChangesAfterCreate, _flyProvider);

    public override IContainerRegistry CreateContainerRegistry(
        string name,
        bool createDefaultImage = true
    ) => new FlyContainerRegistry(name, name);

    public IContainerRegistry CreateContainerRegistry(string name, string appName) =>
        new FlyContainerRegistry(name, appName);

    public override ICompute CreateCompute(
        string name,
        IContainerRegistry registry,
        string? imageName = null,
        string imageTag = "latest",
        IContainerImage? containerImage = null,
        ComputeServiceType? serviceType = null
    )
    {
        if (serviceType is not null && serviceType != ComputeServiceType.FlyMachine)
            throw new NotSupportedException(
                $"Fly.io supports {ComputeServiceType.FlyMachine}, not {serviceType}."
            );

        return new FlyMachineCompute(
            name,
            registry,
            imageName,
            imageTag,
            containerImage,
            _orgSlug,
            _region,
            _flyProvider
        );
    }
}
