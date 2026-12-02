using Pulumi;
using Pulumi.DigitalOcean;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.DigitalOcean;

/// <summary>A managed DigitalOcean Kubernetes cluster.</summary>
public sealed class DigitalOceanKubernetesCluster : IKubernetesCluster
{
    private readonly Lazy<Output<string>> _kubeconfig;
    public string Name { get; }
    public CloudProvider Provider => CloudProvider.DigitalOcean;
    public Output<string> Arn => Cluster.Id;
    public KubernetesCluster Cluster { get; }

    /// <summary>Looks up fresh, expiring DOKS credentials once per deployment when accessed.</summary>
    public Output<string> Kubeconfig => _kubeconfig.Value;

    internal DigitalOceanKubernetesCluster(
        string name,
        KubernetesCluster cluster,
        ProviderResource provider
    )
    {
        Name = name;
        Cluster = cluster;
        _kubeconfig = new(() =>
            Output.CreateSecret(
                GetKubernetesCluster
                    .Invoke(
                        new() { Name = Cluster.Name },
                        new InvokeOutputOptions { Provider = provider, DependsOn = { Cluster } }
                    )
                    .Apply(result =>
                    {
                        var config = result.KubeConfigs.FirstOrDefault()?.RawConfig;
                        return !string.IsNullOrWhiteSpace(config)
                            ? config
                            : throw new InvalidOperationException(
                                "DigitalOcean returned an empty kubeconfig."
                            );
                    })
            )
        );
    }
}
