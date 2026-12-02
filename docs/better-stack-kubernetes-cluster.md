# Provision a Better Stack Kubernetes cluster

One `pulumi up` can provision the cluster, worker pool, and workloads. The helper reads the cluster-admin kubeconfig from the zone API after the infrastructure is created and passes it to the Kubernetes provider as a Pulumi secret. [Better Stack kubeconfig API](https://betterstack.com/docs/cloud/api/kubernetes-clusters/kubeconfig-kubernetes-cluster/)

```csharp
using Pulumi;
using Pulumi.Kubernetes.Core.V1;
using Pulumi.Kubernetes.Types.Inputs.Meta.V1;
using PulumiCrossCloud.BetterStack;

return await Deployment.RunAsync(() =>
{
    var config = new Config();
    var cluster = new BetterStackKubernetesCluster("app", new()
    {
        Name = "app",
        DeletionProtection = config.GetBoolean("deletionProtection") ?? true,
        TeamId = config.Require("teamId"),
        ApiAllowedCidrs = { config.Require("deployCidr") },
    }, config.Require("serverType"), 2);

    var provider = cluster.CreateProvider("app-k8s");
    _ = new Namespace("workloads", new()
    {
        Metadata = new ObjectMetaArgs { Name = "workloads" },
    }, new() { Provider = provider });
});
```

1. Select the intended stack. Supply `BETTERSTACK_API_TOKEN` from your secret manager. Set `betterstack:availabilityZone`, `teamId`, `serverType`, and `deployCidr` with `pulumi config set`. Choose a worker type available in that zone with at least 4 vCPUs and 4 GB RAM. Use the public CIDR of the deployment runner or its VPN. [Better Stack cluster setup](https://betterstack.com/docs/cloud/kubernetes/getting-started/)
2. Run `pulumi up` from an allowed network. The Kubernetes provider uses the new cluster's credentials during the same update. To use a separately supplied kubeconfig, call the overload `CreateProvider(name, kubeconfig)`.

The shared `IKubernetesCluster` contract exposes the cluster's provider identity and secret `Kubeconfig` output. Pass that output to any native Kubernetes provider or workload stack that accepts kubeconfig.

To remove the cluster, set `pulumi config set deletionProtection false`, apply that change, then run `pulumi destroy`. Before replacing the control plane, remove workloads while the old cluster is still reachable.

For a custom API, set `betterstack:endpoint` to its base URL, including any gateway path prefix. The helper appends `/v1/kubernetes-clusters/{id}/kubeconfig`. An unparented cluster also accepts `BETTERSTACK_ENDPOINT` when the stack has no endpoint configured. When passing an explicit Better Stack provider, set its `Endpoint` directly. Preview leaves the kubeconfig unknown and sends no credential request.

When using the factory with `CustomResourceOptions.Parent`, pass the parent's Better Stack provider in `CustomResourceOptions.Provider` to enable automatic kubeconfig lookup. Pulumi's .NET SDK keeps the parent's effective provider map internal. If only the parent is supplied, set `BetterStackKubernetesClusterArgs.Kubeconfig` to separately obtained credentials. Consumers can then read them through `IKubernetesCluster.Kubeconfig`.
