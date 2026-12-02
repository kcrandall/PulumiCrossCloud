using Pulumi;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.BetterStack;

/// <summary>Settings for an application deployed to an existing Better Stack Kubernetes cluster.</summary>
public sealed class BetterStackKubernetesOptions : IComputeProviderOptions
{
    /// <summary>An existing namespace. Omit to use the Kubernetes provider's namespace.</summary>
    public Input<string>? Namespace { get; init; }

    /// <summary>The name of an existing image-pull secret in the workload namespace.</summary>
    public Input<string>? ImagePullSecretName { get; init; }
}
