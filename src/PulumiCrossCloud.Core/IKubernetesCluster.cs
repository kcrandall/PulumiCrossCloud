using Pulumi;

namespace PulumiCrossCloud.Core;

/// <summary>A Kubernetes API target for deploying workloads.</summary>
public interface IKubernetesCluster : ICloudResource
{
    /// <summary>Secret kubeconfig contents for connecting to the cluster.</summary>
    Output<string> Kubeconfig { get; }
}

/// <summary>Provisions managed Kubernetes clusters using the cloud provider's native settings.</summary>
public interface IKubernetesClusterFactory<in TArgs>
{
    /// <summary>Creates a cluster. Per-resource Pulumi options take precedence over factory defaults.</summary>
    IKubernetesCluster CreateKubernetesCluster(string name, TArgs args, CustomResourceOptions? options = null);
}
