# Deploy to a managed Kubernetes cluster

Use `IKubernetesClusterFactory<TArgs>.CreateKubernetesCluster` to provision a control plane with the cloud provider's native settings. It returns an `IKubernetesCluster` with a logical name, cloud provider, resource identifier, and secret kubeconfig. A workload can use the same code for any of the targets below.

```csharp
using Pulumi.Kubernetes.Core.V1;
using Pulumi.Kubernetes.Types.Inputs.Meta.V1;
using PulumiCrossCloud.Core;

static Namespace CreateWorkloadNamespace(string name, IKubernetesCluster cluster)
{
    var provider = new Pulumi.Kubernetes.Provider($"{name}-k8s", new()
    {
        KubeConfig = cluster.Kubeconfig,
        ClusterIdentifier = cluster.Arn,
    });
    return new Namespace(name, new()
    {
        Metadata = new ObjectMetaArgs { Name = name },
    }, new() { Provider = provider });
}
```

| Cloud | Factory arguments | Workload access |
| --- | --- | --- |
| AWS EKS | `Pulumi.Aws.Eks.ClusterArgs` | The kubeconfig runs `aws eks get-token` on the deployment runner. Grant the runtime principal cluster access. Use `AwsEksExecAuthOptions` to select a CLI profile or role explicitly. Provision a node group, Fargate profile, or EKS Auto Mode capacity for pods. [AWS guide](https://docs.aws.amazon.com/eks/latest/userguide/create-kubeconfig.html) |
| Azure AKS | `Pulumi.AzureNative.ContainerService.ManagedClusterArgs` | The provider reads the cluster-user kubeconfig on demand. The provisioning identity needs permission to list user credentials. Entra-enabled clusters can require `kubelogin` and a noninteractive login method on the runner. [AKS access](https://learn.microsoft.com/en-us/azure/aks/control-kubeconfig-access) |
| Google GKE | `Pulumi.Gcp.Container.ClusterArgs` | Install `gke-gcloud-auth-plugin`. It uses the runner's gcloud identity by default. Set `UseApplicationDefaultCredentialsForKubernetes = true` on the factory to use ADC. Ensure the runner can reach the selected IP or DNS endpoint. [GKE access](https://docs.cloud.google.com/kubernetes-engine/docs/how-to/cluster-access-for-kubectl) |
| DigitalOcean DOKS | `Pulumi.DigitalOcean.KubernetesClusterArgs` | The adapter retrieves a fresh kubeconfig on first access per deployment. Credentials can expire. Use a reachable cluster endpoint and supply any client tooling the returned kubeconfig requires. [DOKS credentials](https://docs.digitalocean.com/reference/terraform/reference/resources/kubernetes_cluster/) |
| Better Stack | `BetterStackKubernetesClusterArgs` (native cluster arguments, worker type, and worker count) | The provider reads the admin kubeconfig from the zone API and provisions workloads in the same update. [Cluster and workload example](better-stack-kubernetes-cluster.md) |
| Fly Kubernetes (closed beta) | Existing cluster reference via `FlyCloudResourceFactory.ReferenceKubernetesCluster(name, kubeconfig)` | Supply a secret kubeconfig for an FKS cluster you already operate. Its lifecycle stays with the owner. The bundled Fly extension provider calls an unsupported status command after creating a cluster. [Fly beta availability](https://community.fly.io/t/agones-and-fly-kubernetes/25457/2) · [Fly CLI commands](https://github.com/superfly/flyctl/blob/master/internal/command/extensions/kubernetes/kubernetes.go) |

Cluster creation uses the native provider's ordinary IAM, networking, billing, and worker settings. The principal that creates a control plane and the identity that runs `kubectl` or Pulumi Kubernetes workloads can differ. For teardown after credential rotation or expiry, run an update to refresh the workload provider's credentials before destroying the stack.

The other provider packages in this repository expose services such as databases, application hosting, DNS, and observability. Their integrations can be consumed from Kubernetes without provisioning the cluster itself.
