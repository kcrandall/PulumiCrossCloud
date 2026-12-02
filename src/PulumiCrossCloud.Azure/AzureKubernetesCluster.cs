using System.Text;
using Pulumi;
using Pulumi.AzureNative.ContainerService;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.Azure;

/// <summary>An AKS cluster with its cluster-user kubeconfig.</summary>
public sealed class AzureKubernetesCluster : IKubernetesCluster
{
    private readonly Lazy<Output<string>> _kubeconfig;

    internal AzureKubernetesCluster(
        string name,
        ManagedCluster cluster,
        Input<string> resourceGroupName,
        ProviderResource? provider
    )
    {
        Name = name;
        Cluster = cluster;
        _kubeconfig = new(() =>
            Output.CreateSecret(
                Output
                    .Tuple(cluster.Id, cluster.Name, resourceGroupName.ToOutput())
                    .Apply(async state =>
                    {
                        var (_, clusterName, group) = state;
                        var credentials = await ListManagedClusterUserCredentials.InvokeAsync(
                            new() { ResourceGroupName = group, ResourceName = clusterName },
                            new() { Parent = cluster, Provider = provider }
                        );
                        if (
                            credentials.Kubeconfigs.IsDefaultOrEmpty
                            || string.IsNullOrWhiteSpace(credentials.Kubeconfigs[0].Value)
                        )
                            throw new InvalidOperationException(
                                "AKS returned no cluster-user kubeconfig."
                            );

                        return Encoding.UTF8.GetString(
                            Convert.FromBase64String(credentials.Kubeconfigs[0].Value)
                        );
                    })
            )
        );
    }

    public string Name { get; }
    public ManagedCluster Cluster { get; }
    public Output<string> Arn => Cluster.Id;
    public CloudProvider Provider => CloudProvider.Azure;
    public Output<string> Kubeconfig => _kubeconfig.Value;
}
