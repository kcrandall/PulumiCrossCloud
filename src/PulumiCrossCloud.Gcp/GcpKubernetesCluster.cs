using System.Text.Json;
using Pulumi;
using Pulumi.Gcp.Container;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.Gcp;

/// <summary>A GKE cluster and the credentials for reaching its control plane.</summary>
public sealed class GcpKubernetesCluster(string name, Cluster cluster, bool useApplicationDefaultCredentials = false) : IKubernetesCluster
{
    public Cluster Cluster { get; } = cluster;
    public string Name => name;
    public CloudProvider Provider => CloudProvider.GCP;
    public Output<string> Arn => Cluster.Id;
    public Output<string> Kubeconfig { get; } =
        Output.CreateSecret(
            Output
                .Tuple(
                    cluster.Endpoint,
                    cluster.PrivateClusterConfig,
                    cluster.ControlPlaneEndpointsConfig,
                    cluster.MasterAuth
                )
                .Apply(settings =>
                {
                    var (endpoint, privateConfig, controlPlane, auth) = settings;
                    var dns = controlPlane?.IpEndpointsConfig?.Enabled == false;
                    if (dns)
                        endpoint = controlPlane?.DnsEndpointConfig?.Endpoint;
                    else if (privateConfig?.EnablePrivateEndpoint == true)
                        endpoint = privateConfig.PrivateEndpoint;

                    if (string.IsNullOrWhiteSpace(endpoint))
                        throw new InvalidOperationException(
                            $"GKE cluster '{name}' returned no endpoint."
                        );

                    var connection = new Dictionary<string, string>
                    {
                        ["server"] = $"https://{endpoint}",
                    };
                    if (!dns)
                    {
                        if (string.IsNullOrWhiteSpace(auth?.ClusterCaCertificate))
                            throw new InvalidOperationException(
                                $"GKE cluster '{name}' returned no cluster CA."
                            );
                        connection["certificate-authority-data"] = auth.ClusterCaCertificate;
                    }
                    return JsonSerializer.Serialize(
                        new Dictionary<string, object>
                        {
                            ["apiVersion"] = "v1",
                            ["kind"] = "Config",
                            ["clusters"] = new[] { new { name, cluster = connection } },
                            ["contexts"] = new[]
                            {
                                new { name, context = new { cluster = name, user = name } },
                            },
                            ["current-context"] = name,
                            ["users"] = new[]
                            {
                                new
                                {
                                    name,
                                    user = new
                                    {
                                        exec = new
                                        {
                                            apiVersion = "client.authentication.k8s.io/v1beta1",
                                            command = "gke-gcloud-auth-plugin",
                                            provideClusterInfo = true,
                                            args = useApplicationDefaultCredentials ? new[] { "--use_application_default_credentials" } : Array.Empty<string>(),
                                        },
                                    },
                                },
                            },
                        }
                    );
                })
        );
}
