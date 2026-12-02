# Better Stack Cloud

## Choose a resource

| Application requirement | Framework entry point |
| --- | --- |
| Run a container image | `CreateCompute` on an explicit Kubernetes provider. Each workload gets a Deployment. Published ports get a LoadBalancer Service, and a positive replica range (1 ≤ minimum < maximum) enables CPU autoscaling within the worker pool. [Runnable sample](../samples/PulumiCrossCloud.Samples.BetterStackKubernetes) · [Provision a cluster](better-stack-kubernetes-cluster.md) |
| Own an individual host | `CreateMachine` provisions one named server. Change host count by adding or removing individual declarations. |
| Provision PostgreSQL or Valkey | Use the existing `CreatePostgresDatabase` and `CreateMemoryCache` contracts. MySQL and ClickHouse implement `IMySqlDatabase` and `IClickHouseDatabase`. Both inherit `IRelationalDatabase`. See the database example below. |
| Run Kafka | Provision the cluster, topics, and users with native SDK resources. [Kafka sample](better-stack-kafka.md) |
| Manage networks and storage | Use native SDK types for private networks, firewalls, reserved IPs, load balancers, placement groups, volumes, snapshots, and object caches. Object caches require an existing origin bucket. [SDK resource catalog](https://github.com/BetterStackHQ/pulumi-betterstack/tree/v1.5.9/sdk/dotnet) |

## Fixed machines

For a continuously running Linux service, provision a Better Stack Server with an explicit server type and machine count. Regular servers share CPU capacity. Dedicated servers reserve vCPUs for workloads that need predictable CPU time. Better Stack documents both as virtual machines. The public server catalog gives no whole-host tenancy guarantee for general-purpose Linux servers. [Server documentation](https://betterstack.com/docs/cloud/servers/) · [Cloud product catalog](https://betterstack.com/cloud)

## Choosing capacity

| Workload requirement | Recommended starting point |
| --- | --- |
| Small, always-on API or worker | Trial one Regular AM2 in a zone that offers it. The published US East configuration has 2 vCPUs, 2 GB RAM and 40 GB local NVMe. Measure peak resident memory, request latency or queue age under representative load before choosing production capacity. [Regional catalog](https://betterstack.com/pricing?region=us_east) |
| Sustained CPU demand | Benchmark a Dedicated type in the target zone. Use `betterstack server-type list` to select an available size. Schedule resizing during maintenance because a rescale restarts the machine. [Cloud product catalog](https://betterstack.com/cloud) · [Rescale API](https://betterstack.com/docs/cloud/api/servers/rescale-server/) |
| HTTP service that must survive one host failure | Start with two servers spread across physical hosts using a placement group, behind a health-checked load balancer. Size each server to carry the full expected load while its peer is down. Choose the placement group when creating the servers. [Cloud overview](https://betterstack.com/docs/cloud/start/) · [Server configuration](https://betterstack.com/docs/cloud/servers/) · [Load balancers](https://betterstack.com/docs/cloud/load-balancers/) |
| Exclusive physical Linux host | Obtain written confirmation of whole-host allocation, supported hardware and provisioning interface before selecting Better Stack. If physical tenancy is mandatory and unconfirmed, select a provider with an explicit bare-metal offering. Dedicated vCPU allocation alone establishes CPU isolation. [Better Stack compute families](https://betterstack.com/blog/betterstack-launches-cloud/) |

## Pulumi integration considerations

The framework uses Better Stack's official Pulumi SDK. Each call to `CreateMachine` registers one native Server. Give each machine a stable logical name so adding or removing a sibling preserves its identity. The factory passes through native server arguments and Pulumi options, including explicit providers and import IDs. [Official provider and SDK](https://github.com/BetterStackHQ/pulumi-betterstack/tree/v1.5.9)

For physical servers, implement the same `IFixedMachineFactory<TArgs>` capability with the hardware vendor's provisioning resource. For hardware already managed outside Pulumi, expose its inventory identity and addresses through a read-only `IFixedMachine` adapter. This lets consumers handle VMs and physical hosts uniformly while keeping ownership explicit.

Readiness for a container service needs an application health check because Better Stack can report a running VM while first-boot initialization is still executing. Use cloud-init to install a service supervisor or container runtime, and keep long-lived credentials out of its persisted user data. [Terraform server resource](https://registry.terraform.io/providers/BetterStackHQ/betterstack/latest/docs/resources/server) · [Get server API](https://betterstack.com/docs/cloud/api/servers/get-server/) · [Server initialization](https://betterstack.com/docs/cloud/servers/)

Keep persistent application data on a separately managed volume when it must survive server replacement. Use a reserved IP or load balancer when clients need a stable endpoint through replacement. Budget for those resources alongside compute and regional egress. [Cloud storage and networking](https://betterstack.com/docs/cloud/start/) · [Server IP lifecycle](https://betterstack.com/docs/cloud/servers/) · [Pricing](https://betterstack.com/pricing?region=us_east)

## Fixed machines across providers

Pass each factory its native machine arguments and optional Pulumi resource options. Use stable logical names such as `worker-a` and `worker-b` to manage each host independently.

| Factory | Native machine arguments | Public address output |
| --- | --- | --- |
| Better Stack | `Pulumi.BetterStack.ServerArgs` | Server IP addresses |
| AWS | `Pulumi.Aws.Ec2.InstanceArgs` | Primary public IPv4 |
| Azure | `Pulumi.AzureNative.Compute.VirtualMachineArgs` | Allocated public IPs attached through the VM's network interfaces |
| Google Cloud | `Pulumi.Gcp.Compute.InstanceArgs` | External IPv4 and IPv6 in NIC access configurations |
| DigitalOcean | `Pulumi.DigitalOcean.DropletArgs` | Assigned public IPv4 and IPv6 |
| Fly.io | `Pulumi.Fly.MachineArgs` | Empty list. Fly routes public traffic at the app level. |

```csharp
IFixedMachineFactory<Pulumi.Aws.Ec2.InstanceArgs> hosts = new AwsCloudResourceFactory();
IFixedMachine worker = hosts.CreateMachine("worker-a", new()
{
    Ami = config.Require("ami"),
    SubnetId = config.Require("subnetId"),
    InstanceType = "t3.small",
});
```

### EC2 addresses

On AWS, `AwsCloudResourceFactory.CreateMachine` returns the native EC2 ARN and exposes the instance's primary public IPv4 address through `PublicAddresses`. An instance without a primary public IPv4 address returns an empty list. Use the associated network resources for secondary interface addresses and IPv6 routing information.

## Run the sample

From [the sample directory](../samples/PulumiCrossCloud.Samples.BetterStack), initialize a stack and set the following configuration. Supply values from your Better Stack team and zone. Set the API token through your secret manager as `BETTERSTACK_API_TOKEN`. [Provider configuration](https://github.com/BetterStackHQ/terraform-provider-betterstack/blob/v1.5.9/docs/index.md)

```sh
pulumi stack init dev
pulumi config set betterstack:availabilityZone us-west-2a
pulumi config set teamId YOUR_TEAM_ID
pulumi config set sshKeySlug YOUR_REGISTERED_KEY_SLUG
pulumi config set hostname web-1
pulumi config set image ubuntu-26-04
pulumi config set serverType AM1
pulumi preview
```

The provider enables deletion protection by default. Before deliberately destroying or replacing a machine, set `DeletionProtection = false` in its server arguments and apply that change first. [Server lifecycle](https://github.com/BetterStackHQ/terraform-provider-betterstack/blob/v1.5.9/docs/resources/server.md)

## Managed databases

Set `betterstack:teamId`, `betterstack:availabilityZone`, and secret `betterstack:apiToken` (or `BETTERSTACK_API_TOKEN`). Select a private network reachable by the application. The portable PostgreSQL and cache methods take their plans and network IDs from the factory. With the native-argument methods, specify each resource's own network and deletion-protection settings.

```csharp
var factory = new BetterStackCloudResourceFactory
{
    DatabaseSettings = new() { NetworkIds = { network.Id } },
};
var postgres = factory.CreatePostgresDatabase("orders");
IMemoryCacheDatabase cache = factory.CreateMemoryCache("sessions");
Output<string> connection = postgres.ConnectionString;
var caPem = postgres.CaCertificate;
```

Provide the PostgreSQL CA PEM as a file readable by the application and configure the driver’s root certificate path for TLS verification. Keep the connection URI secret. Private Valkey connections can omit the CA. [PostgreSQL client setup](https://betterstack.com/docs/cloud/databases/postgresql/)

The portable PostgreSQL adapter accepts an explicit major version and uses Better Stack’s current default when omitted. For JSON-configured stacks, a serialized `MajorVersion` value is an explicit pin, including the core options default of 17. Better Stack controls minor versions, the admin username, and logical replication settings. Configure database roles and permissions in the database. To deliberately destroy or replace a protected portable database, set `DatabaseSettings.DeletionProtection = false` and apply first.

Connection outputs contain administrative credentials. The adapters read them from Better Stack's zone-specific credentials endpoints when consumed and preserve Pulumi secrecy. Apply PostgreSQL extensions through SQL migrations. Use `CreatePostgresInstance`, `CreateValkeyInstance`, `CreateMySqlDatabase`, or `CreateClickHouseDatabase` to pass native resource arguments. [Database resources and configuration](https://github.com/BetterStackHQ/pulumi-betterstack/tree/v1.5.9/sdk/dotnet)
