# Run nginx on Better Stack Kubernetes

This stack deploys one replica of the public Docker Hub image `library/nginx:stable-alpine` and publishes HTTP port 80 through a Better Stack load balancer.

**For a new cluster**, use a fresh stack, set `BETTERSTACK_API_TOKEN`, and configure the zone, team, worker type, and deployment runner's CIDR. One update creates the cluster, retrieves its kubeconfig as a Pulumi secret, and deploys nginx.

```sh
pulumi stack init dev
pulumi config set createCluster true
pulumi config set betterstack:availabilityZone us-west-2a
pulumi config set clusterName YOUR_CLUSTER_NAME
pulumi config set teamId YOUR_TEAM_ID
pulumi config set serverType YOUR_WORKER_TYPE
pulumi config set deployCidr YOUR_RUNNER_CIDR
pulumi up
pulumi stack output url
```

**For an existing cluster**, use a separate stack with the cluster's kubeconfig.

```sh
pulumi stack init existing
pulumi config set --secret kubeconfig < /path/to/betterstack-kubeconfig.yaml
pulumi up
```

Destroying the existing-cluster stack removes its workload and load balancer. For a stack that owns the cluster, first set `deletionProtection` to `false` and apply, then run `pulumi destroy`. [Cluster lifecycle](../../docs/better-stack-kubernetes-cluster.md)

Set `MinCount` and `MaxCount` to the same positive value for fixed replicas. A positive range enables a CPU-based HorizontalPodAutoscaler. For a background worker, use the worker image, clear `PortForwardings`, and remove the sample’s HTTP `HealthCheckConfiguration`. Configure `ImagePullSecretName` for a private registry, and pass an explicit environment variable name to `AddRequiredSecret` for each workload secret.

For `OnHealthy`, the adapter reads the live Deployment during each update and calls the action when Kubernetes has observed the current generation and all desired replicas are updated, ready, and available. It skips the callback during preview or an incomplete rollout. Pre-health `OnReady` callbacks are unsupported. Provision prerequisites before deploying the workload.

Each published port allows one listener per transport. HTTP and HTTPS use TCP. Better Stack reserves external ports 8402 and 9901. Both are valid container ports behind another public port. [Load balancer services](https://betterstack.com/docs/cloud/load-balancers/)
